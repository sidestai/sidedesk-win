// ============================================================================
// NativeModePanel.xaml.cs — 原生模式面板（~11.5k 行巨文件）
// 已拆 partial：CheckIn(签到) / Countdown(倒计时) / Pomodoro(番茄钟) / ScreenTime(屏幕时长)
// 导航地图：docs/file-map.md ｜ 新增功能继续拆 partial，勿回填本文件
// ============================================================================
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using SideDesk.Models;
using SideDesk.Services;
using SideDesk.Services.Plugins;
using SideDesk.Windows;
using SideDesk.Framework;

namespace SideDesk.Controls
{
    /// <summary>
    /// 本地 UI 模式面板
    /// 负责管理原生控件（分组、便签、剪贴板、系统监控等）
    /// 支持独立自定义布局：每个窗口拥有自己的 Panels 配置
    /// </summary>
    public partial class NativeModePanel : UserControl
    {

        /// <summary>
        /// 抑制“bar 变更广播”标记：tab 切换/主题切换/全局刷新等仅展示场景重渲染时置真，
        /// 避免把非数据变更的重绘广播给其他侧边栏（尤其内嵌网页组件会因此重载闪烁）。
        /// </summary>
        private bool _suppressBarBroadcast = false;

        // 数字员工全局库（懒加载，卡片间共享）
        private DigitalEmployeeManager? _digitalEmployeeManager;
        private DigitalEmployeeManager DigitalEmployees
        {
            get
            {
                if (_digitalEmployeeManager == null)
                {
                    _digitalEmployeeManager = DigitalEmployeeManager.Load();
                    _digitalEmployeeManager.EnsureDefault();
                }
                return _digitalEmployeeManager;
            }
        }

        // 服务实例
        private KeyboardHookService? _keyboardHookService;
        private MouseHookService? _mouseHookService;
        private QuickGroupUIService? _quickGroupUIService;

        // 分组面板容器（供 QuickGroupUIService 使用）
        private StackPanel? _groupPanel;

        // 窗口展开/收缩
        private bool _isExpanded = false;
        private double _originalWidth = 0;
        private const double EXPAND_WIDTH = 100;

        // 系统指标卡片 UI 引用（CPU / 内存 / 网络，随系统信息卡片渲染创建）
        private Border? _cpuCard;
        private Border? _memoryCard;
        private Border? _netCard;
        // 网络卡显示模式：false=实时速率，true=今日累计总流量（点击切换，仅会话内内存态）
        private bool _netShowTotal;

        // 初始化标志
        private bool _isInitialized = false;

        // 顶层面板拖拽排序指示器（编辑模式下上下拖动卡片/分组调换位置）
        // 指示器为 XAML 中的常驻叠加层 panelDropIndicator，不再动态插入/移除子元素，避免布局抖动

        // 右键菜单打开时记录的插入位置：当右键点在两个卡片之间时，新增卡片插入到该位置；null 表示按默认追加
        private int? _pendingInsertIndex;

        // 今日待办到点提醒
        private DispatcherTimer? _todoReminderTimer;
        private static readonly HashSet<string> _remindedTodoIds = new();

        // 剪贴板历史
        private ClipboardService? _clipboardService;
        private StackPanel? _clipboardHistoryContainer;
        private Popup? _clipboardHistoryPopup;
        /// <summary>剪贴板历史→收藏拖拽的自定义数据格式</summary>
        private const string ClipboardDragFormat = "SideDesk/ClipboardEntry";

        // 对话框实例
        private AIChatDialog? _aiChatDialog;
        private SideDesk.Windows.AIChatWebWindow? _aiChatWebWindow;
        private WindowUsagePanel? _windowUsagePanel;

        /// <summary>请求主窗口调整宽度</summary>
        public event Action<double>? RequestWidthChange;

        /// <summary>当前活跃的原生面板实例（供本地桥等外部入口落地新增卡片，如数据模板市场）</summary>
        public static NativeModePanel? Instance { get; private set; }

        /// <summary>会话内是否已弹出过数据连接方式选择对话框（每个会话只弹一次）</summary>
        private static bool _dashboardModePrompted;

        public NativeModePanel()
        {
            InitializeComponent();
            Instance = this;
            Loaded += NativeModePanel_Loaded;
            Unloaded += NativeModePanel_Unloaded;

            // 底部状态栏统计初始 Tooltip（窄侧边栏数字可能被截断，悬停看完整精确值；后续由计数回调持续刷新）
            keyCountText.ToolTip = FormatKeyCountTooltip(_keyboardHookService?.TodayKeyCount ?? 0);
            mouseDistText.ToolTip = FormatMouseDistanceTooltip(_mouseHookService?.TodayMouseDistance ?? 0);

            // 鼠键记录器开关（每条侧边栏独立）：关闭时不装钩子、状态栏整条隐藏
            ApplyKeyMouseRecorderState();

            // 订阅主题变更事件，重建所有面板（独立卡片 + 快捷分组）以应用新主题颜色
            App.ThemeChanged += () =>
            {
                // 主题切换时所有面板各自重建，属仅展示重渲染，不广播给其他侧边栏
                _suppressBarBroadcast = true;
                try { RenderPanels(); }
                finally { _suppressBarBroadcast = false; }
            };
        }

        /// <summary>
        /// 设置主窗口引用
        /// </summary>
        public void SetMainWindow(MainWindow mainWindow)
        {
            _mainWindow = mainWindow;
            if (_quickGroupUIService != null)
                _quickGroupUIService.OwnerWindow = mainWindow;
        }

        /// <summary>
        /// 加载指定窗口配置并渲染面板
        /// </summary>
        public void LoadWindow(WindowConfig config, WindowConfigManager manager)
        {
            _currentWindowConfig = config;
            _configManager = manager;
            _isEditMode = false;  // 每次启动/加载都强制非编辑模式，编辑状态不持久化

            // 确保全局服务已启动（只启动一次）
            InitializeGlobalServices();

            // tab 切换/加载属于“仅展示”：其他侧边栏共享同一 WindowConfig 实例、数据已一致，无需广播
            _suppressBarBroadcast = true;
            try { RenderPanels(); }
            finally { _suppressBarBroadcast = false; }
            RefreshToolsBar();  // 刷新底部工具栏
            ApplyKeyMouseRecorderState();  // 切换微屏后按该微屏的鼠键记录器开关装/卸钩子与显隐状态栏
        }

        /// <summary>
        /// 初始化本地 UI 内容（只执行一次）— 兼容旧调用
        /// </summary>
        public void Initialize()
        {
            InitializeGlobalServices();
        }

        /// <summary>
        /// 全局服务初始化（只执行一次）
        /// </summary>
        private void InitializeGlobalServices()
        {
            if (_isInitialized) return;
            _isInitialized = true;

            // 初始化键盘和鼠标钩子服务
            _keyboardHookService = new KeyboardHookService();
            _keyboardHookService.KeyCountChanged += OnKeyCountChanged;

            _mouseHookService = new MouseHookService();
            _mouseHookService.MouseDistanceChanged += OnMouseDistanceChanged;

            // 系统指标（CPU/内存/网络）采样为进程级单例，常驻后台采样；面板订阅刷新（Unloaded 退订防泄漏）
            SystemMetricsService.Instance.MetricsChanged += OnSystemMetricsChanged;

            // 启用拖放
            AllowDrop = true;
            Drop += NativeModePanel_Drop;
            PreviewDragOver += NativeModePanel_PreviewDragOver;

            // 剪贴板监控随面板初始化启动（随时记录，供历史弹窗展示最近 50 条）
            EnsureClipboardServiceStarted();

            // 顶层面板拖拽排序（编辑模式下上下拖动卡片/分组调换位置），只订阅一次
            dynamicContent.AllowDrop = true;
            dynamicContent.DragOver += DynamicContent_DragOver;
            dynamicContent.DragLeave += DynamicContent_DragLeave;
            dynamicContent.Drop += DynamicContent_Drop;

            // 置顶区拖放（编辑模式下拖入/拖出置顶区、区内调序），只订阅一次
            pinnedContent.AllowDrop = true;
            pinnedContent.DragOver += PinnedContent_DragOver;
            pinnedContent.DragLeave += PinnedContent_DragLeave;
            pinnedContent.Drop += PinnedContent_Drop;

            // 今日待办到点提醒（每 30 秒检查一次）
            _todoReminderTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _todoReminderTimer.Tick += TodoReminderTick;
            _todoReminderTimer.Start();

            Framework.RuntimeLog.Debug("[NativeModePanel] global services initialized");
        }

        private void NativeModePanel_Loaded(object sender, RoutedEventArgs e)
        {
            StartServices();
        }

        private void NativeModePanel_Unloaded(object sender, RoutedEventArgs e)
        {
            // 退订远程语音浮层状态事件（EnsureVoiceQrPopup 中订阅；单例服务常驻，不退订会泄漏面板）
            var mobileVoice = MobileVoiceService.Instance;
            mobileVoice.SessionStarted -= VoiceQrPopup_OnSessionStarted;
            mobileVoice.SessionStopRequested -= VoiceQrPopup_OnSessionStop;
            mobileVoice.SessionAborted -= VoiceQrPopup_OnSessionAborted;

            // 退订系统指标事件（单例常驻，不退订会泄漏面板）
            SystemMetricsService.Instance.MetricsChanged -= OnSystemMetricsChanged;

            StopServices();
        }

        /// <summary>启动所有后台服务</summary>
        public void StartServices()
        {
            // 鼠键记录器未开启时不装钩子（状态栏显隐由 ApplyKeyMouseRecorderState 统一管）
            if (_currentWindowConfig?.KeyMouseRecorderEnabled != true) return;
            _keyboardHookService?.Start();
            _mouseHookService?.Start();
        }

        /// <summary>停止所有后台服务</summary>
        public void StopServices()
        {
            _keyboardHookService?.Stop();
            _mouseHookService?.Stop();
            _quickGroupUIService?.Shutdown();
        }

        /// <summary>
        /// 应用当前微屏的「鼠键记录器」开关（每条侧边栏独立配置）：开启 = 安装全局键鼠钩子计数并显示状态栏；关闭 = 卸载钩子且状态栏整条隐藏。
        /// 开启时同步回显一次当前计数（钩子回调只在有新输入时触发，切换瞬间需要立即刷新）。
        /// </summary>
        private void ApplyKeyMouseRecorderState()
        {
            bool on = _currentWindowConfig?.KeyMouseRecorderEnabled == true;
            statusBarBorder.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (on)
            {
                _keyboardHookService?.Start();
                _mouseHookService?.Start();
                int keys = _keyboardHookService?.TodayKeyCount ?? 0;
                long dist = _mouseHookService?.TodayMouseDistance ?? 0;
                keyCountText.Text = $"⌨ {KeyboardHookService.FormatCount(keys)}";
                keyCountText.ToolTip = FormatKeyCountTooltip(keys);
                mouseDistText.Text = $"🖱 {MouseHookService.FormatDistance(dist)}";
                mouseDistText.ToolTip = FormatMouseDistanceTooltip(dist);
            }
            else
            {
                _keyboardHookService?.Stop();
                _mouseHookService?.Stop();
            }
        }

        #region 动态面板渲染

        /// <summary>
        /// 根据当前窗口配置渲染所有面板
        /// </summary>
        /// <summary>外部触发重新渲染面板（例如设置变更后）。</summary>
        public void RefreshLayout()
        {
            // 全局刷新（设置变更）或被其他侧边栏广播触发的重渲染：仅本地重绘、不再回播，避免窗口间级联
            _suppressBarBroadcast = true;
            try { RenderPanels(); }
            finally { _suppressBarBroadcast = false; }
        }

        private Emoji.Wpf.TextBlock? _pinnedPlaceholder; // 置顶区拖放目标占位提示（仅拖拽期间临时显示，复用实例避免重复创建）

        /// <summary>内嵌网页组件（WebBaidu 等）实例跟踪：全量重绘前统一释放，避免 WebView2 浏览器进程泄漏</summary>
        private readonly List<Microsoft.Web.WebView2.Wpf.WebView2> _panelWebViews = new();

        private void DisposePanelWebViews()
        {
            foreach (var wv in _panelWebViews)
            {
                try { wv.Dispose(); }
                catch (Exception ex) { Framework.RuntimeLog.Debug($"[NativeModePanel] failed to dispose embedded web component: {ex.Message}"); }
            }
            _panelWebViews.Clear();
        }

        /// <summary>卡片字号换算（设计基准 12）：卡片内各处字号随 设置→外观→卡片内字体大小 同步缩放；标题用 FS(13) 即自动大 1 号</summary>
        private static double FS(double designSize) => Framework.AppSettings.Instance.FS(designSize);

        private void RenderPanels()
        {
            // 卡片内字体大小：卡内未显式指定字号的文本继承此值（显式字号经 FS() 换算跟随）
            this.FontSize = Framework.AppSettings.Instance.CardFontSize;
            DisposePanelWebViews();
            dynamicContent.Children.Clear();
            pinnedContent.Children.Clear();

            // 重置快捷分组服务引用：避免切换到「无快捷分组面板」的窗口时，
            // 面板级拖放仍使用上一个窗口遗留的服务，导致文件被拖到其他窗口的分组。
            // 同时停掉旧服务的后台计时器，避免定时器泄漏（不关闭已打开的窗口）。
            _quickGroupUIService?.StopWatchers();
            _quickGroupUIService = null;
            _groupPanel = null;

            if (_currentWindowConfig == null)
            {
                pinnedArea.Visibility = Visibility.Collapsed;
                return;
            }

            // 行级同步：通知 CloudSyncService 数据可能变更（防抖 2s 后自动推送）
            Services.CloudSyncService.Instance.NotifyRowsChanged();

            bool hasPinned = false;
            foreach (var panel in _currentWindowConfig.Panels)
            {
                // 分组内的置顶子面板：提取到置顶区显示（BuildGroupWidget 会跳过这些子面板）
                if (panel.Type == PanelType.Group && panel.ChildPanels != null && !panel.IsPinned)
                {
                    foreach (var child in panel.ChildPanels)
                    {
                        if (!child.IsPinned) continue;
                        var childWidget = CreatePanelWidget(child);
                        if (childWidget != null)
                        {
                            if (childWidget is FrameworkElement cwfe && cwfe.Uid != "wrapHandled")
                                childWidget = WrapResizable(cwfe, child);
                            pinnedContent.Children.Add(childWidget);
                            hasPinned = true;
                        }
                    }
                }

                var widget = BuildPanelWidget(panel);
                if (widget != null)
                {
                    // 置顶卡片渲染到置顶区（压缩下方滚动区高度），其余渲染到滚动区
                    if (panel.IsPinned)
                    {
                        pinnedContent.Children.Add(widget);
                        hasPinned = true;
                    }
                    else
                    {
                        dynamicContent.Children.Add(widget);
                    }
                }
            }

            // 置顶区可见性（无置顶项时整块隐藏）
            SyncPinnedAreaVisibility(hasPinned);

            // 空窗口提示：反色半透明浮层（底=BrushTextMain@80% + 字=BrushBG，项目反色配色规范）+ 纯文字，
            // 窄边栏不变形，壁纸等任意背景下清晰可读；点击第二行打开添加卡片对话框
            if (_currentWindowConfig.Panels.Count == 0)
            {
                var hintStack = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center
                };

                // 说明文字
                hintStack.Children.Add(new Emoji.Wpf.TextBlock
                {
                    Text = Framework.Lang.T("nativePanel.rightClickToAdd"),
                    Foreground = (Brush)FindResource("BrushBG"),
                    Opacity = 0.75,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 11,
                    Margin = new Thickness(0, 0, 0, 6)
                });

                // 可点击文字行：打开添加卡片对话框（下划线 + 手型光标）
                var linkText = new Emoji.Wpf.TextBlock
                {
                    Text = Framework.Lang.T("nativePanel.clickToAddCard"),
                    Foreground = (Brush)FindResource("BrushBG"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    TextDecorations = TextDecorations.Underline,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                linkText.MouseLeftButtonUp += (s, ev) => ShowAddCardDialog();
                linkText.MouseEnter += (s, ev) => linkText.Opacity = 0.8;
                linkText.MouseLeave += (s, ev) => linkText.Opacity = 1;
                hintStack.Children.Add(linkText);

                // 反色半透明底：克隆主题画刷再调透明度，避免污染全局资源
                var scrim = ((Brush)FindResource("BrushTextMain")).Clone();
                scrim.Opacity = 0.8;

                var hintCard = new Border
                {
                    Child = hintStack,
                    Background = scrim,
                    CornerRadius = Services.ThemeTokens.Radius(8),
                    Padding = new Thickness(12, 10, 12, 10),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 50, 8, 0)
                };

                dynamicContent.Children.Add(hintCard);
            }

            // 重新渲染后，更新瞬移窗口区（编辑模式切换时需要重建）
            if (_teleportedWindows.Count > 0)
            {
                UpdateTeleportWidget();
            }

            // 本次渲染若源于对 bar 数据的修改（增删改卡片/排序等），通知其他正在显示同一 bar 的侧边栏同步刷新；
            // 仅展示场景（tab 切换/主题切换/全局刷新）由 _suppressBarBroadcast 抑制，避免级联与无谓重载。
            if (!_suppressBarBroadcast)
                BroadcastBarToOtherWindows();
        }

        /// <summary>
        /// 广播当前 bar（微屏）的变更：通知其他正在显示同一 bar 的侧边栏同步刷新，
        /// 使在任一侧边栏上对卡片的增删改都能实时反映到显示同一 bar 的其他侧边栏。
        /// 发起变更的本窗口已自行渲染，作为 except 排除，避免重复重绘。
        /// </summary>
        private void BroadcastBarToOtherWindows()
        {
            var barId = _currentWindowConfig?.Id;
            if (string.IsNullOrEmpty(barId) || _mainWindow == null) return;
            ((App)Application.Current).RefreshWindowsShowingBar(barId, _mainWindow);
        }

        /// <summary>构建单个面板的可渲染 widget（可调高包装 + 面板 Id 标记 + 编辑模式拖拽手柄），供全量/增量渲染复用</summary>
        private UIElement? BuildPanelWidget(PanelItem panel)
        {
            var widget = CreatePanelWidget(panel);
            if (widget == null) return null;

            // 未走 WrapWidget 的自定义卡片，在顶层统一附加可调高能力（编辑模式显示拖拽手柄）
            if (widget is FrameworkElement wfe && wfe.Uid != "wrapHandled")
                widget = WrapResizable(wfe, panel);

            // 标记面板 Id（供右键位置插入计算）；长按拖拽常挂（#93：排序不再要求编辑模式）
            if (widget is FrameworkElement fe)
            {
                fe.Tag = panel.Id;
                AttachPanelDragHandlers(fe, panel);
            }
            return widget;
        }

        /// <summary>当前配置是否存在置顶面板（含分组内被置顶的子面板）</summary>
        private bool AnyPinnedPanels()
        {
            if (_currentWindowConfig == null) return false;
            foreach (var p in _currentWindowConfig.Panels)
            {
                if (p.IsPinned) return true;
                if (p.Type == PanelType.Group && p.ChildPanels != null && p.ChildPanels.Any(c => c.IsPinned)) return true;
            }
            return false;
        }

        /// <summary>同步置顶区可见性：有置顶卡片时显示；无置顶项时整块隐藏（占位提示一并清理）</summary>
        private void SyncPinnedAreaVisibility(bool hasPinned)
        {
            pinnedArea.Visibility = hasPinned ? Visibility.Visible : Visibility.Collapsed;
            if (!hasPinned && _pinnedPlaceholder != null)
                pinnedContent.Children.Remove(_pinnedPlaceholder);
        }

        /// <summary>编辑模式下置顶区为空时临时展开并附占位提示，作为拖放目标；拖拽结束后由发起方调用 SyncPinnedAreaVisibility 还原</summary>
        private void BeginPinnedDropTarget()
        {
            if (AnyPinnedPanels()) return; // #93 拖拽置顶不再要求编辑模式
            if (_pinnedPlaceholder == null)
            {
                _pinnedPlaceholder = new Emoji.Wpf.TextBlock
                {
                    Text = Framework.Lang.T("nativePanel.dragToPinHint"),
                    Foreground = (Brush)FindResource("BrushTextMuted"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 4, 0, 2),
                    FontSize = 12,
                    Opacity = 0.6
                };
            }
            if (!pinnedContent.Children.Contains(_pinnedPlaceholder))
                pinnedContent.Children.Add(_pinnedPlaceholder);
            pinnedArea.Visibility = Visibility.Visible;
        }

        /// <summary>
        /// 增量插入新增的顶层面板 widget：不重建已有卡片，保留滚动位置与各面板运行状态。
        /// panelIndex 为面板在 Panels 中的下标（AddPanelToGroupOrTop 返回）。
        /// </summary>
        private void InsertPanelWidgetIncremental(PanelItem panel, int panelIndex)
        {
            var widget = BuildPanelWidget(panel);
            if (widget == null) { RenderPanels(); return; } // 构建失败兜底全量重绘

            if (panel.IsPinned)
            {
                pinnedContent.Children.Add(widget);
            }
            else
            {
                // 首个卡片加入时，滚动区里只有“右键添加卡片”空态占位，先清掉
                if (_currentWindowConfig != null && _currentWindowConfig.Panels.Count == 1)
                    dynamicContent.Children.Clear();

                // 滚动区实际插入位置 = 排在前面的非置顶面板数（置顶面板渲染在置顶区）
                int childIndex = 0;
                if (_currentWindowConfig != null)
                {
                    for (int i = 0; i < panelIndex && i < _currentWindowConfig.Panels.Count; i++)
                        if (!_currentWindowConfig.Panels[i].IsPinned) childIndex++;
                }
                if (childIndex > dynamicContent.Children.Count) childIndex = dynamicContent.Children.Count;
                dynamicContent.Children.Insert(childIndex, widget);
            }

            SyncPinnedAreaVisibility(AnyPinnedPanels());
            if (_teleportedWindows.Count > 0)
                UpdateTeleportWidget();
        }

        /// <summary>
        /// 根据 PanelType 创建对应的 UI 组件
        /// </summary>
        private UIElement? CreatePanelWidget(PanelItem item)
            {
                return item.Type switch
                {
                PanelType.QuickGroup => BuildQuickGroupWidget(item),
                PanelType.StickyNotes => BuildStickyNotesWidget(item),
                PanelType.Clipboard => BuildClipboardWidget(item),
                PanelType.SystemMonitor => BuildSystemMonitorWidget(item),
                PanelType.UsageStats => BuildUsageStatsWidget(item),
                PanelType.AIChat => BuildAIChatWidget(item),
                PanelType.FileArea => BuildFileAreaWidget(item),
                PanelType.ClipboardHistory => BuildClipboardHistoryWidget(item),
                PanelType.DataDashboard => BuildDataDashboardWidget(item),
                PanelType.Timer => BuildTimerWidget(item),
                PanelType.TodoList => BuildTodoWidget(item),
                PanelType.SignalLight => BuildSignalLightWidget(item),
                PanelType.CheckIn => BuildCheckInWidget(item),
                PanelType.DigitalEmployee => BuildDigitalEmployeeWidget(item),
                PanelType.Friend => BuildFriendWidget(item),
                PanelType.ImageCarousel => BuildImageCarouselWidget(item),
                PanelType.DailyActivity => BuildDailyActivityWidget(item),
                PanelType.Calendar => BuildCalendarWidget(item),
                PanelType.Plugin => BuildPluginWidget(item),
                PanelType.ScreenTime => BuildScreenTimeWidget(item),
                PanelType.Countdown => BuildCountdownWidget(item),
                PanelType.Pomodoro => BuildPomodoroWidget(item),
                PanelType.WebBaidu => BuildWebBaiduWidget(item),
                PanelType.Group => BuildGroupWidget(item),
                _ => null
            };
        }

        /// <summary>
        /// 通用面板包裹器：基于 ModuleControl 基础组件，提供统一的标题、菜单、外框、拖拽能力
        /// </summary>
        private UIElement WrapWidget(string defaultTitle, UIElement content, PanelItem item, Action? onAddClick = null, ContextMenu? actionMenu = null, string? addMenuHeader = null, bool fillContent = false)
        {
            addMenuHeader ??= Framework.Lang.T("common.add");
            var module = CreateModuleControl(defaultTitle, item, fillMode: fillContent);

            // 将 onAddClick 转为自定义菜单项（编辑模式下也保留：
            // 否则新建卡片自动进入编辑模式后，用户找不到“向当前卡片添加内容”的入口，
            // 只能走右键菜单重新新建一个同类卡片）
            if (onAddClick != null)
            {
                var addMi = new MenuItem { Header = addMenuHeader };
                addMi.Click += (s, e) => onAddClick();
                module.AddCustomMenuItem(addMi);
            }

            // 将 actionMenu 的菜单项合并为自定义菜单项
            if (actionMenu != null)
            {
                var items = new List<UIElement>();
                foreach (var mi in actionMenu.Items)
                {
                    if (mi is MenuItem menuItem)
                    {
                        var copy = new MenuItem { Header = menuItem.Header };
                        // 复制点击事件（通过重新触发原始菜单项的 Click）
                        var original = menuItem;
                        copy.Click += (s, e) => original.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, original));
                        items.Add(copy);
                    }
                }
                if (items.Count > 0) module.AddCustomMenuItems(items);
            }

            module.SetContent(content);
            return module;
        }

        /// <summary>空状态提示文本：点击直接触发添加动作（透明背景覆盖整个区域，手型光标）</summary>
        private UIElement BuildEmptyAddTip(string text, Action onAdd, Thickness? margin = null)
        {
            var tip = new Emoji.Wpf.TextBlock
            {
                Text = text,
                Foreground = (Brush)FindResource("BrushTextMuted"),
                Background = Brushes.Transparent, // 命中整个区域而非仅文字笔画
                FontSize = 12,
                Opacity = 0.7,
                Margin = margin ?? new Thickness(2, 2, 0, 2),
                Cursor = Cursors.Hand
            };
            tip.MouseLeftButtonUp += (s, e) => onAdd();
            return tip;
        }

        /// <summary>创建 ModuleControl 实例并注入回调（fillMode：内容无滚动条铺满，如内嵌网页）</summary>
        private ModuleControl CreateModuleControl(string defaultTitle, PanelItem item, bool groupMode = false, bool fillMode = false)
        {
            var module = new ModuleControl(item, defaultTitle, _isEditMode, _configManager, groupMode, fillMode)
            {
                OnRenderPanels = () => RenderPanels(),
                OnRemovePanel = (p) => RemovePanel(p),
                OnShowSettings = (p, t) => ShowPanelSettingsDialog(p, t),
                OnRenamePanel = (p, t) => PromptRenamePanel(p, t),
                // 窗口级引用分享限制下发到每个卡片（与卡片自身限制叠加）
                WindowEditBlocked = _currentWindowConfig?.IsShareReadOnly ?? false
            };

            // 卡片级分享（已同步且有窗口 ServerId 时显示；引用导入的卡片需分享者授予再分享权限）
            var app = (App)Application.Current;
            if (!string.IsNullOrEmpty(item.ServerId)
                && !string.IsNullOrEmpty(_currentWindowConfig?.ServerId)
                && !string.IsNullOrEmpty(app.AppSettings.AccountToken)
                && (item.ShareMode != "reference" || item.AllowReShare))
            {
                // Tag=keepWhenReadOnly：只读卡片若允许再分享，菜单项不被禁用
                var shareMi = new MenuItem { Header = Framework.Lang.T("nativePanel.shareModule"), Tag = "keepWhenReadOnly" };
                shareMi.Click += (_, _) => ShareModule_Click(item);
                module.AddCustomMenuItem(shareMi);
            }

            return module;
        }

        /// <summary>构建「置顶显示」可勾选菜单项：勾选后卡片固定渲染在滚动区上方的置顶区，压缩滚动区高度</summary>
        private MenuItem BuildPinMenuItem(PanelItem item)
        {
            var mi = new MenuItem
            {
                Header = Framework.Lang.T("nativePanel.pinOnTop"),
                IsCheckable = true,
                IsChecked = item.IsPinned
            };
            mi.Click += (s, e) =>
            {
                item.IsPinned = mi.IsChecked;
                _configManager?.Save();
                RenderPanels();
            };
            return mi;
        }

        /// <summary>
        /// 将卡片内容包入可约束高度的 ScrollViewer：
        /// 设置了 item.PanelHeight 时应用固定高度并内部滚动；未设置时为自动高度。
        /// 内容未溢出（无法滚动）时将滑轮事件转发给外层页面，避免吞掉页面滚动。
        /// </summary>
        private ScrollViewer BuildResizableHost(UIElement content, PanelItem item, bool fillViewport = true)
        {
            var host = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = content
            };
            if (item.PanelHeight.HasValue && item.PanelHeight.Value > 0)
            {
                host.Height = item.PanelHeight.Value;
                // 固定高度时，让内容至少擑满可视区域：短内容填满整个卡片，长内容仍可滚动。
                // 快捷卡片传 fillViewport:false：项保持自然高度，不随面板高度拉伸。
                if (fillViewport && content is FrameworkElement cfe)
                {
                    cfe.SetBinding(FrameworkElement.MinHeightProperty,
                        new System.Windows.Data.Binding(nameof(ScrollViewer.ViewportHeight)) { Source = host });
                }
            }

            host.PreviewMouseWheel += (s, e) =>
            {
                var sv = (ScrollViewer)s;
                if ((e.Delta < 0 && sv.VerticalOffset >= sv.ScrollableHeight) ||
                    (e.Delta > 0 && sv.VerticalOffset <= 0))
                {
                    e.Handled = true;
                    (sv.Parent as UIElement)?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
                    {
                        RoutedEvent = UIElement.MouseWheelEvent,
                        Source = sv
                    });
                }
            };
            return host;
        }

        /// <summary>卡片高度拖拽进行中标志：为 true 时抑制顶层面板的拖拽调序逻辑，避免二者冲突。</summary>
        private bool _resizingModule;

        /// <summary>
        /// 创建卡片底部拖拽手柄：拖拽调整内容区高度并持久化到 item.PanelHeight；双击恢复自动高度。
        /// emphasized：无外框卡片（如快捷卡片）的手柄悬浮在内容下方间隙中、无背景衬托，
        /// 需加大命中区域与线条可见度，否则用户无法发现。
        /// </summary>
        private Border CreateResizeGrip(ScrollViewer host, PanelItem item, bool emphasized = false)
        {
            const double MinHeight = 48;
            var grip = new Border
            {
                Height = emphasized ? 10 : 6,
                Background = Brushes.Transparent,
                Cursor = Cursors.SizeNS,
                Margin = new Thickness(0, 1, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                ToolTip = Framework.Lang.T("nativePanel.dragToAdjustHeightHint")
            };
            var line = new Border
            {
                Width = emphasized ? 46 : 34,
                Height = emphasized ? 4 : 3,
                CornerRadius = new CornerRadius(1.5),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = (Brush)FindResource("BrushTextMuted"),
                Opacity = emphasized ? 0.6 : 0.35
            };
            grip.Child = line;
            grip.MouseEnter += (s, e) => line.Opacity = emphasized ? 1.0 : 0.8;
            grip.MouseLeave += (s, e) => line.Opacity = emphasized ? 0.6 : 0.35;

            bool dragging = false, moved = false;
            double startY = 0, startHeight = 0;
            grip.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount == 2)
                {
                    host.ClearValue(FrameworkElement.HeightProperty);
                    // 同时清除内容的 MinHeight 绑定（固定高度时曾绑定到视口高度），否则卡片仍被钉在原高度无法收缩
                    if (host.Content is FrameworkElement contentFe)
                        System.Windows.Data.BindingOperations.ClearBinding(contentFe, FrameworkElement.MinHeightProperty);
                    item.PanelHeight = null;
                    _configManager?.Save();
                    dragging = false;
                    _resizingModule = false;
                    grip.ReleaseMouseCapture();
                    e.Handled = true;
                    return;
                }
                dragging = true;
                moved = false;
                _resizingModule = true;
                startY = e.GetPosition(this).Y;
                startHeight = (double.IsNaN(host.Height) || host.Height <= 0) ? host.ActualHeight : host.Height;
                grip.CaptureMouse();
                e.Handled = true;
            };
            grip.MouseMove += (s, e) =>
            {
                if (!dragging) return;
                double dy = e.GetPosition(this).Y - startY;
                if (!moved && Math.Abs(dy) < 3) return;  // 微小位移视为单击，不改变高度
                moved = true;
                double h = startHeight + dy;
                if (h < MinHeight) h = MinHeight;
                host.Height = h;
            };
            grip.MouseLeftButtonUp += (s, e) =>
            {
                if (!dragging) return;
                dragging = false;
                _resizingModule = false;
                grip.ReleaseMouseCapture();
                if (moved)  // 仅真实拖拽才持久化高度，避免单击误将高度固定
                {
                    item.PanelHeight = host.Height;
                    _configManager?.Save();
                }
                e.Handled = true;
            };
            grip.LostMouseCapture += (s, e) => { _resizingModule = false; };
            return grip;
        }

        /// <summary>
        /// 为未走 WrapWidget 的自定义卡片统一附加「可调整高度」能力：
        /// 优先将拖拽手柄放入卡片外框内部底部（与 WrapWidget 卡片视觉一致，而非悬浮在卡片下方）；
        /// 编辑模式才显示手柄并允许拖拽。WrapWidget 已自带手柄，不在此重复包裹（通过 Uid 标记区分）。
        /// </summary>
        private UIElement WrapResizable(FrameworkElement widget, PanelItem item)
        {
            // 带固定标题栏的卡片（标题栏 Uid = panelHeader）：标题栏保持固定，仅标题栏下方到底部的内容参与滚动
            if (widget is Border headerCard && headerCard.Child is StackPanel ms
                && ms.Children.Count >= 1 && ms.Children[0] is FrameworkElement hdr && hdr.Uid == PanelHeaderUid)
            {
                // 拆分“标题栏”与“其余内容”
                var contentChildren = ms.Children.Cast<UIElement>().Skip(1).ToList();
                ms.Children.Clear();
                headerCard.Child = null;

                UIElement content;
                if (contentChildren.Count == 1)
                {
                    content = contentChildren[0];
                }
                else
                {
                    var cs = new StackPanel();
                    foreach (var c in contentChildren) cs.Children.Add(c);
                    content = cs;
                }

                var contentHost = BuildResizableHost(content, item);
                var outer = new StackPanel();
                outer.Children.Add(hdr);
                outer.Children.Add(contentHost);
                if (_isEditMode)
                    outer.Children.Add(CreateResizeGrip(contentHost, item));
                headerCard.Child = outer;
                return headerCard;
            }

            // 标准卡片：将卡片内容包入可约束高度的 ScrollViewer，手柄置于卡片外框内部底部
            if (widget is Border card && card.Child is UIElement inner)
            {
                card.Child = null; // 先解除与外框的父关系，再交给 ScrollViewer 托管
                var host = BuildResizableHost(inner, item);
                if (!_isEditMode)
                {
                    card.Child = host;
                    return card;
                }
                var innerStack = new StackPanel();
                innerStack.Children.Add(host);
                innerStack.Children.Add(CreateResizeGrip(host, item));
                card.Child = innerStack;
                return card;
            }

            // 回退：非标准外框卡片（如快捷卡片直接返回裸内容），在顶层包裹。
            // 此类卡片没有卡片背景衬托，手柄悬浮在内容下方间隙中，必须用强调样式才可见。
            var spacing = widget.Margin;
            widget.Margin = new Thickness(0);
            var outerHost = BuildResizableHost(widget, item);
            if (!_isEditMode)
            {
                outerHost.Margin = spacing;
                return outerHost;
            }
            var stack = new StackPanel { Margin = spacing };
            stack.Children.Add(outerHost);
            stack.Children.Add(CreateResizeGrip(outerHost, item, emphasized: true));
            return stack;
        }

        private void RemovePanel(PanelItem item)
        {
            if (_currentWindowConfig == null || _configManager == null) return;

            // 先从顶层面板列表删除
            if (_currentWindowConfig.Panels.Remove(item))
            {
                _configManager.Save();
                NotifyServerDeletePanel(item);
                RenderPanels();
                TryUnloadOrphanPlugin(item);
                RequestGCAfterRemoval();
                return;
            }

            // 再从分组的子面板列表中删除
            foreach (var group in _currentWindowConfig.Panels.Where(p => p.Type == PanelType.Group && p.ChildPanels != null))
            {
                if (group.ChildPanels!.Remove(item))
                {
                    _configManager.Save();
                    NotifyServerDeletePanel(item);
                    RenderPanels();
                    TryUnloadOrphanPlugin(item);
                    RequestGCAfterRemoval();
                    return;
                }
            }
        }

        /// <summary>
        /// 卡片删除后通知服务端软删除对应 item（Group 类型由服务端连带删子项）。
        /// 旧版只删本地不通知服务端，残留的 item 会被结构对账“补齐缺失”重新带回本地，
        /// 造成已删除卡片“复活”/导入副本重复。
        /// </summary>
        private static void NotifyServerDeletePanel(PanelItem item)
        {
            try
            {
                var app = (App)Application.Current;
                var settings = app.AppSettings;
                if (!settings.EnableCloudSync || string.IsNullOrEmpty(settings.AccountToken)) return;
                if (string.IsNullOrEmpty(item.ServerId)) return;
                _ = Services.CloudSyncService.Instance.DeleteItemOnServerAsync(item.ServerId!);
            }
            catch (System.Exception ex)
            {
                Framework.RuntimeLog.Debug($"[NativeModePanel] failed to notify server to delete module: {ex.Message}");
            }
        }

        /// <summary>卡片级分享：创建分享链接（传入 itemServerId）</summary>
        private async void ShareModule_Click(PanelItem item)
        {
            var barServerId = _currentWindowConfig?.ServerId;

            // 如果卡片还没有 ServerId，调用轻量接口创建
            if (string.IsNullOrEmpty(item.ServerId))
            {
                if (string.IsNullOrEmpty(barServerId))
                {
                    MessageBox.Show(Framework.Lang.T("nativePanel.windowNotSynced"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                var newId = await Services.CloudSyncService.Instance.EnsureItemServerIdAsync(item, barServerId);
                if (string.IsNullOrEmpty(newId))
                {
                    MessageBox.Show(Framework.Lang.T("nativePanel.moduleSyncFailedCannot"), Framework.Lang.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            var itemServerId = item.ServerId;

            // 复用统一的创建分享对话框（卡片级：附带 itemServerId）
            ThemedMessageBox.ShowCreateShareDialog(Window.GetWindow(this), barServerId!, itemServerId, Framework.Lang.T("nativePanel.shareModule"));
        }

        /// <summary>删除插件面板后，若所有窗口配置中均无该插件的引用，则卸载 DLL 释放内存。</summary>
        private void TryUnloadOrphanPlugin(PanelItem removedItem)
        {
            if (removedItem.Type != PanelType.Plugin || string.IsNullOrEmpty(removedItem.PluginId))
                return;

            var pluginId = removedItem.PluginId;

            // 遍历所有窗口配置，检查是否还有其他面板引用同一插件
            bool stillReferenced = _configManager!.Windows.Any(wc =>
                wc.Panels.Any(p => IsPluginReference(p, pluginId)));

            if (!stillReferenced)
            {
                Services.Plugins.PluginLoaderService.Instance.UnloadPlugin(pluginId);
                Framework.RuntimeLog.Debug($"[NativeModePanel] plugin {pluginId} has no remaining references, DLL unloaded");

                // AssemblyLoadContext.Unload() 是异步的，实际需要 Gen2 GC 才能回收 ALC 及其程序集。
                // 延迟执行避免阻塞 UI；必须 Gen2 + WaitForPendingFinalizers + 二次 Collect。
                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    System.Threading.Thread.Sleep(500);
                    GC.Collect(2, GCCollectionMode.Forced);
                    GC.WaitForPendingFinalizers();
                    GC.Collect(2, GCCollectionMode.Forced);

                    // 修剪工作集，让 Task Manager 能看到内存下降（OS 否则不会立即回收物理页）
                    try
                    {
                        using var proc = System.Diagnostics.Process.GetCurrentProcess();
                        NativeMethods.SetProcessWorkingSetSize(proc.Handle, -1, -1);
                    }
                    catch { /* ignore */ }

                    Framework.RuntimeLog.Debug($"[NativeModePanel] plugin {pluginId} ALC reclaim completed");
                });
            }
        }

        private static bool IsPluginReference(PanelItem p, string pluginId)
        {
            if (p.Type == PanelType.Plugin && p.PluginId == pluginId)
                return true;
            // 分组内的子面板也要检查
            if (p.Type == PanelType.Group && p.ChildPanels != null)
                return p.ChildPanels.Any(c => c.Type == PanelType.Plugin && c.PluginId == pluginId);
            return false;
        }

        /// <summary>卡片删除后延迟触发 GC，回收大对象内存（图片/位图等）。
        /// 使用延迟避免阻塞 UI；仅收集 Gen0/Gen1 以降低性能影响。</summary>
        private static void RequestGCAfterRemoval()
        {
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                System.Threading.Thread.Sleep(500); // 等待 Unloaded 事件处理完毕
                GC.Collect(1, GCCollectionMode.Optimized);
            });
        }

        /// <summary>弹出对话框修改面板/分组标题</summary>
        private void PromptRenamePanel(PanelItem item, string defaultTitle)
        {
            var current = string.IsNullOrEmpty(item.Title) ? defaultTitle : item.Title;
            var dialog = new RenameDialog(Framework.Lang.T("common.rename"), current)
            {
                Owner = Window.GetWindow(this)
            };
            if (dialog.ShowDialog() == true)
            {
                var newTitle = dialog.NewName;
                item.Title = string.IsNullOrEmpty(newTitle) ? null : newTitle;
                _configManager?.Save();
                RenderPanels();
            }
        }

        #endregion

        #region Panel Builders

        /// <summary>构建分组容器：可展开/收起、右键添加卡片</summary>
        private UIElement BuildGroupWidget(PanelItem item)
        {
            item.ChildPanels ??= new List<PanelItem>();

            // 基于 ModuleControl 基础组件（Group 模式：无 ScrollViewer、无 resize、自定义菜单）
            var module = CreateModuleControl(Framework.Lang.T("common.group"), item, groupMode: true);
            module.BGColorOverride = item.BGColor ?? item.GroupBGColor;
            module.SetMenuButtonContent("⋯");
            module.SetHeaderMargin(new Thickness(0, 0, 0, item.IsExpanded ? 6 : 0));

            // 展开/收起箭头按钮
            var arrowBtn = new Button
            {
                Content = item.IsExpanded ? "▼" : "▶",
                Width = 16, Height = 16,
                Background = Brushes.Transparent,
                Foreground = (Brush)FindResource("BrushTextMuted"),
                BorderThickness = new Thickness(0),
                FontSize = FS(9),
                Padding = new Thickness(0),
                Cursor = Cursors.Hand
            };
            module.InsertHeaderLeft(arrowBtn);

            // 内容区（子面板）：高度完全由内部卡片撑开，分组自身不设固定高度、不加滚动条
            var contentPanel = new StackPanel
            {
                Visibility = item.IsExpanded ? Visibility.Visible : Visibility.Collapsed
            };

            // 右键菜单：添加卡片到分组
            var groupContextMenu = new ContextMenu();
            int pendingGroupInsertIdx = -1; // 右键位置对应的插入索引
            groupContextMenu.Opened += (s, ev) =>
            {
                // 根据鼠标在 contentPanel 中的 Y 坐标计算插入位置
                var pos = Mouse.GetPosition(contentPanel);
                double y = 0;
                pendingGroupInsertIdx = 0;
                foreach (UIElement child in contentPanel.Children)
                {
                    if (child is not FrameworkElement cfe) continue;
                    double h = cfe.ActualHeight + cfe.Margin.Top + cfe.Margin.Bottom;
                    if (pos.Y < y + h / 2) break;
                    y += h;
                    pendingGroupInsertIdx++;
                }
            };
            var addSubMenu = new MenuItem { Header = Framework.Lang.T("common.addModule") };
            foreach (var (header, type) in new (string, PanelType)[]
            {
                (Framework.Lang.T("common.shortcut"), PanelType.QuickGroup),
                (Framework.Lang.T("common.stickyNotes"), PanelType.StickyNotes),
                (Framework.Lang.T("common.todayTodos"), PanelType.TodoList),
                (Framework.Lang.T("common.clipboardFavorites"), PanelType.Clipboard),
                (Framework.Lang.T("common.systemInfo"), PanelType.SystemMonitor),
                // 暂时隐藏「使用统计」入口（需要时取消注释恢复）
                // (Framework.Lang.T("common.usageStatistics"), PanelType.UsageStats),
                (Framework.Lang.T("common.fileArea"), PanelType.FileArea),
                (Framework.Lang.T("common.dataDashboard"), PanelType.DataDashboard),
                (Framework.Lang.T("common.timer"), PanelType.Timer),
                (Framework.Lang.T("common.countdown"), PanelType.Countdown),
                (Framework.Lang.T("common.pomodoroAlarm"), PanelType.Pomodoro),
                (Framework.Lang.T("common.signalLight"), PanelType.SignalLight),
                (Framework.Lang.T("common.checkIn"), PanelType.CheckIn),
                (Framework.Lang.T("common.imageCarousel"), PanelType.ImageCarousel),
                (Framework.Lang.T("common.dailyActivity"), PanelType.DailyActivity),
                (Framework.Lang.T("common.calendar"), PanelType.Calendar),
                (Framework.Lang.T("common.friends"), PanelType.Friend),
                (Framework.Lang.T("common.screenTime"), PanelType.ScreenTime),
                (Framework.Lang.T("settings.baiduSearch"), PanelType.WebBaidu)
            })
            {
                var mi = new MenuItem { Header = header };
                var panelType = type;
                mi.Click += (s, ev) => AddModuleToGroup(item, panelType, pendingGroupInsertIdx);
                addSubMenu.Items.Add(mi);
            }
            // 插件子菜单（分组内添加插件）
            var groupPluginSub = new MenuItem { Header = Framework.Lang.T("common.plugins") };
            groupPluginSub.Items.Add(new MenuItem { Header = Framework.Lang.T("nativePanel.loading"), IsEnabled = false }); // 占位项，让 WPF 识别为子菜单并显示箭头
            groupPluginSub.SubmenuOpened += (s, ev) =>
            {
                groupPluginSub.Items.Clear();
                var plugins = PluginLoaderService.Instance.Plugins;
                if (plugins.Count == 0)
                {
                    groupPluginSub.Items.Add(new MenuItem { Header = Framework.Lang.T("nativePanel.noLoadedPlugins"), IsEnabled = false });
                    return;
                }
                foreach (var p in plugins)
                {
                    var pmi = new MenuItem { Header = $"{p.Config.Icon} {p.Config.DisplayName}" };
                    var pid = p.Config.Id;
                    var capturedGroup = item;
                    pmi.Click += (s2, ev2) =>
                    {
                        InsertChildPanel(capturedGroup, new PanelItem
                        {
                            Type = PanelType.Plugin,
                            PluginId = pid,
                            Title = $"{p.Config.Icon} {p.Config.DisplayName}"
                        }, pendingGroupInsertIdx);
                        _configManager?.Save();
                        RenderPanels();
                    };
                    groupPluginSub.Items.Add(pmi);
                }
            };
            addSubMenu.Items.Add(new Separator());
            addSubMenu.Items.Add(groupPluginSub);
            // 添加数据块：子菜单展开时加载设置中的数据项（模版）
            var groupDataBlockSub = new MenuItem { Header = Framework.Lang.T("nativePanel.addDataBlock") };
            groupDataBlockSub.Items.Add(new MenuItem { Header = Framework.Lang.T("nativePanel.loading"), IsEnabled = false });
            var capturedGroup2 = item;
            groupDataBlockSub.SubmenuOpened += (s, ev) =>
                PopulateDataBlockMenu(groupDataBlockSub, tpl => AddDataBlockToGroup(capturedGroup2, tpl, pendingGroupInsertIdx), () =>
                {
                    var customItem = ShowAddDashboardItemDialog();
                    if (customItem != null)
                    {
                        InsertChildPanel(capturedGroup2, new PanelItem
                        {
                            Type = PanelType.DataDashboard,
                            DashboardItems = new List<DataDashboardItem>(customItem)
                        }, pendingGroupInsertIdx);
                        _configManager?.Save();
                        if (_configManager != null) Services.DataPollingService.Instance.SyncFromConfigs(_configManager);
                        RenderPanels();
                    }
                });
            addSubMenu.Items.Add(groupDataBlockSub);
            groupContextMenu.Items.Add(addSubMenu);
            groupContextMenu.Items.Add(new Separator());
            var editGroupCtxMi = new MenuItem { Header = Framework.Lang.T("nativePanel.editGroup") };
            editGroupCtxMi.Click += (s, ev) => ShowPanelSettingsDialog(item, Framework.Lang.T("common.group"));
            groupContextMenu.Items.Add(editGroupCtxMi);
            var copyGroupCtxMi = new MenuItem { Header = Framework.Lang.T("nativePanel.duplicateGroup") };
            copyGroupCtxMi.Click += (s, ev) => DuplicateGroup(item);
            groupContextMenu.Items.Add(copyGroupCtxMi);
            groupContextMenu.Items.Add(BuildPinMenuItem(item));
            var deleteGroupItem = new MenuItem { Header = Framework.Lang.T("nativePanel.deleteGroup") };
            deleteGroupItem.Click += (s, ev) => ConfirmRemoveGroup(item);
            groupContextMenu.Items.Add(deleteGroupItem);
            module.SetModuleContextMenu(groupContextMenu);
            module.Header.ContextMenu = groupContextMenu;

            // 填充子面板内容
            foreach (var child in item.ChildPanels)
            {
                if (child.IsPinned) continue; // 已置顶的子面板由 RenderPanels 提取到置顶区渲染
                var widget = CreatePanelWidget(child);
                if (widget == null) continue;
                // 与顶层渲染一致：未走 WrapWidget 的自定义卡片（如快捷卡片）也附加可调高能力，
                // 否则编辑模式下分组内的此类卡片没有底部拖拽手柄、无法调整高度（PanelHeight 也不生效）
                if (widget is FrameworkElement cwfe && cwfe.Uid != "wrapHandled")
                    widget = WrapResizable(cwfe, child);
                contentPanel.Children.Add(widget);
            }

            // 展开/收起事件
            arrowBtn.Click += (s, e) =>
            {
                item.IsExpanded = !item.IsExpanded;
                contentPanel.Visibility = item.IsExpanded ? Visibility.Visible : Visibility.Collapsed;
                arrowBtn.Content = item.IsExpanded ? "▼" : "▶";
                module.SetHeaderMargin(new Thickness(0, 0, 0, item.IsExpanded ? 6 : 0));
                _configManager?.Save();
            };

            module.SetContent(contentPanel);
            return module;
        }

        /// <summary>卡片/分组设置对话框：修改标题和背景色</summary>
        private void ShowPanelSettingsDialog(PanelItem item, string defaultTitle)
        {
            bool isGroup = item.Type == PanelType.Group;
            var dialog = new Window
            {
                Title = isGroup ? Framework.Lang.T("nativePanel.groupSettings") : Framework.Lang.T("common.moduleSettings"),
                Width = 380,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = Window.GetWindow(this),
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Background = (Brush)FindResource("BrushDialogBG"),
                Foreground = (Brush)FindResource("BrushTextMain")
            };
            dialog.SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(dialog, App.IsCurrentThemeLight());

            var root = new StackPanel { Margin = new Thickness(16) };

            // 名称
            root.Children.Add(new TextBlock
            {
                Text = isGroup ? Framework.Lang.T("nativePanel.groupNameFull") : Framework.Lang.T("nativePanel.moduleName"),
                FontSize = 12,
                Foreground = (Brush)FindResource("BrushTextSec"),
                Margin = new Thickness(0, 0, 0, 6)
            });
            var titleBox = new EmojiTextBox
            {
                // 未自定义标题的卡片 Title 为 null，回退显示默认标题（与卡片上实际显示的一致），避免空名称
                Text = string.IsNullOrEmpty(item.Title) ? defaultTitle : item.Title,
                Margin = new Thickness(0, 0, 0, 14)
            };
            root.Children.Add(titleBox);

            // 归属选择（个人 / 团队）
            root.Children.Add(new TextBlock
            {
                Text = Framework.Lang.T("common.ownership"),
                FontSize = 12,
                Foreground = (Brush)FindResource("BrushTextSec"),
                Margin = new Thickness(0, 0, 0, 6)
            });
            var ownerCombo = new ComboBox
            {
                Style = (Style)FindResource("GlobalComboBoxStyle"),
                Margin = new Thickness(0, 0, 0, 14)
            };
            ownerCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("common.personal"), Tag = null });
            ownerCombo.SelectedIndex = 0;
            root.Children.Add(ownerCombo);

            // 归属提示文本（团队共享说明）
            var ownerHint = new TextBlock
            {
                Text = "",
                FontSize = 11,
                Foreground = (Brush)FindResource("BrushTextMuted"),
                Margin = new Thickness(0, -10, 0, 10),
                TextWrapping = TextWrapping.Wrap
            };
            root.Children.Add(ownerHint);

            // 异步加载团队列表
            string? pendingTeamId = item.OwnerType == "team" ? item.TeamId : null;
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                var app = (App)Application.Current;
                if (string.IsNullOrEmpty(app.AppSettings.AccountToken)) return; // 未登录只有个人

                var teams = await Services.TeamService.Instance.ListTeamsAsync();
                if (teams == null) return;

                await Dispatcher.InvokeAsync(() =>
                {
                    foreach (var t in teams)
                        ownerCombo.Items.Add(new ComboBoxItem { Content = t.Name, Tag = t.Id });

                    // 编辑模式恢复原团队选中
                    if (!string.IsNullOrEmpty(pendingTeamId))
                    {
                        for (int i = 1; i < ownerCombo.Items.Count; i++)
                        {
                            if ((ownerCombo.Items[i] as ComboBoxItem)?.Tag as string == pendingTeamId)
                            { ownerCombo.SelectedIndex = i; break; }
                        }
                    }
                });
            });

            ownerCombo.SelectionChanged += (s, e) =>
            {
                var selected = ownerCombo.SelectedItem as ComboBoxItem;
                bool isTeam = !string.IsNullOrEmpty(selected?.Tag as string);
                ownerHint.Text = isTeam
                    ? Framework.Lang.T("nativePanel.teamVisibleOtherTeam")
                    : "";
            };

            // 背景色
            root.Children.Add(new TextBlock
            {
                Text = Framework.Lang.T("common.backgroundColor"),
                FontSize = 12,
                Foreground = (Brush)FindResource("BrushTextSec"),
                Margin = new Thickness(0, 0, 0, 6)
            });

            string? selectedColor = isGroup ? (item.BGColor ?? item.GroupBGColor) : item.BGColor;
            Border? selectedSwatch = null;
            var accentBrush = (Brush)FindResource("BrushAccent");
            var colorPanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };

            // “默认”选项（跟随主题）
            var defaultSwatch = new Border
            {
                Width = 28, Height = 28,
                Margin = new Thickness(0, 0, 6, 6),
                CornerRadius = Services.ThemeTokens.Radius(4),
                Background = (Brush)FindResource("BrushInputBG"),
                BorderBrush = selectedColor == null ? accentBrush : Brushes.Transparent,
                BorderThickness = new Thickness(2),
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = Framework.Lang.T("common.default"), FontSize = 9,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = (Brush)FindResource("BrushTextMuted")
                }
            };
            if (selectedColor == null) selectedSwatch = defaultSwatch;
            defaultSwatch.MouseLeftButtonUp += (s, e) =>
            {
                selectedColor = null;
                if (selectedSwatch != null) selectedSwatch.BorderBrush = Brushes.Transparent;
                selectedSwatch = defaultSwatch;
                defaultSwatch.BorderBrush = accentBrush;
            };
            colorPanel.Children.Add(defaultSwatch);

            var presetColors = new[]
            {
                "#1E293B", "#2D3748", "#374151", "#3B4252",
                "#1A3A5C", "#1C4532", "#4A1D1D", "#4C1D95",
                "#7C2D12", "#164E63", "#3F6212", "#701A75"
            };
            foreach (var c in presetColors)
            {
                var swatch = new Border
                {
                    Width = 28, Height = 28,
                    Margin = new Thickness(0, 0, 6, 6),
                    CornerRadius = Services.ThemeTokens.Radius(4),
                    Background = (SolidColorBrush)new BrushConverter().ConvertFrom(c)!,
                    BorderBrush = string.Equals(c, selectedColor, StringComparison.OrdinalIgnoreCase) ? accentBrush : Brushes.Transparent,
                    BorderThickness = new Thickness(2),
                    Cursor = Cursors.Hand,
                    Tag = c
                };
                if (string.Equals(c, selectedColor, StringComparison.OrdinalIgnoreCase)) selectedSwatch = swatch;
                swatch.MouseLeftButtonUp += (s, e) =>
                {
                    selectedColor = (string)swatch.Tag!;
                    if (selectedSwatch != null) selectedSwatch.BorderBrush = Brushes.Transparent;
                    selectedSwatch = swatch;
                    swatch.BorderBrush = accentBrush;
                };
                colorPanel.Children.Add(swatch);
            }
            root.Children.Add(colorPanel);

            // 自定义颜色输入
            var customDock = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
            customDock.Children.Add(new TextBlock
            {
                Text = Framework.Lang.T("settings.custom"), VerticalAlignment = VerticalAlignment.Center, FontSize = 11,
                Foreground = (Brush)FindResource("BrushTextSec")
            });
            var customBox = new TextBox
            {
                Text = selectedColor ?? "",
                Style = (Style)FindResource("GlobalTextBoxStyle"),
                FontSize = 11, Width = 100
            };
            customDock.Children.Add(customBox);
            var applyColorBtn = new Button
            {
                Content = Framework.Lang.T("common.apps"), FontSize = FS(10), Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(6, 0, 0, 0),
                Style = (Style)FindResource("GhostButtonStyle")
            };
            applyColorBtn.Click += (s, e) =>
            {
                var txt = customBox.Text.Trim();
                if (string.IsNullOrEmpty(txt)) return;
                try
                {
                    new BrushConverter().ConvertFrom(txt);
                    selectedColor = txt;
                    if (selectedSwatch != null) selectedSwatch.BorderBrush = Brushes.Transparent;
                    selectedSwatch = null;
                }
                catch { MessageBox.Show(Framework.Lang.T("nativePanel.invalidColorValue"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning); }
            };
            customDock.Children.Add(applyColorBtn);
            root.Children.Add(customDock);

            // 按钮区
            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancelBtn = new Button
            {
                Content = Framework.Lang.T("common.cancel"), Width = 75, MinHeight = 30, Margin = new Thickness(0, 0, 10, 0),
                Style = (Style)FindResource("StandardButtonStyle")
            };
            cancelBtn.Click += (s, e) => dialog.Close();
            var saveBtn = new Button
            {
                Content = Framework.Lang.T("common.save"), Width = 75, MinHeight = 30, IsDefault = true,
                Style = (Style)FindResource("StandardButtonStyle")
            };
            saveBtn.Click += async (s, e) =>
            {
                item.Title = string.IsNullOrWhiteSpace(titleBox.Text) ? null : titleBox.Text.Trim();
                item.BGColor = selectedColor;

                // 归属变更检测与实时更新
                var ownerItem = ownerCombo.SelectedItem as ComboBoxItem;
                string? newTeamId = ownerItem?.Tag as string;
                string newOwnerType = string.IsNullOrEmpty(newTeamId) ? "personal" : "team";
                string? newTeamName = string.IsNullOrEmpty(newTeamId) ? null : ownerItem?.Content as string;

                bool ownerChanged = item.OwnerType != newOwnerType || item.TeamId != newTeamId;
                if (ownerChanged)
                {
                    item.OwnerType = newOwnerType;
                    item.TeamId = newTeamId;
                    item.TeamName = newTeamName;
                }
                // 团队卡片每次保存都对齐服务端（修复历史脏数据：本地已是团队但服务器 corp_id 仍为空）；
                // 个人卡片仅在归属变化时推送；分组内子卡片不在此补创建，留给全量同步
                bool needSync = ownerChanged || item.OwnerType == "team";
                if (needSync)
                {
                    var isTopLevel = _currentWindowConfig?.Panels.Contains(item) == true;
                    var syncResult = await Services.CloudSyncService.Instance.UpdateItemOwnershipAsync(item,
                        isTopLevel ? _currentWindowConfig : null);
                    if (syncResult == false)
                    {
                        // 同步失败不阻断本地保存（下次全量同步会重试），但明确提示用户
                        var err = Services.CloudSyncService.Instance.LastOwnershipError;
                        MessageBox.Show(Framework.Lang.TF("nativePanel.ownershipSavedLocallyBut", err),
                            Framework.Lang.T("settings.syncNotice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }

                _configManager?.Save();
                RenderPanels();
                dialog.Close();
            };
            btnPanel.Children.Add(cancelBtn);
            btnPanel.Children.Add(saveBtn);
            root.Children.Add(btnPanel);

            dialog.Content = root;
            dialog.ShowDialog();
        }

        /// <summary>构建“卡片设置”菜单项</summary>
        private MenuItem BuildSettingsMenuItem(PanelItem item, string defaultTitle)
        {
            var mi = new MenuItem { Header = Framework.Lang.T("common.moduleSettings") };
            mi.Click += (s, e) => ShowPanelSettingsDialog(item, defaultTitle);
            return mi;
        }

        /// <summary>复制分组：深拷贝分组及其子面板，插入到原分组后方</summary>
        private void DuplicateGroup(PanelItem item)
        {
            if (_currentWindowConfig == null || _configManager == null) return;

            var json = Newtonsoft.Json.JsonConvert.SerializeObject(item);
            var clone = Newtonsoft.Json.JsonConvert.DeserializeObject<PanelItem>(json);
            if (clone == null) return;

            RegeneratePanelIds(clone);
            var baseTitle = string.IsNullOrEmpty(item.Title) ? Framework.Lang.T("common.group") : item.Title;
            clone.Title = Framework.Lang.TF("common.copySuffix", baseTitle);

            var idx = _currentWindowConfig.Panels.IndexOf(item);
            _currentWindowConfig.Panels.Insert(idx >= 0 ? idx + 1 : _currentWindowConfig.Panels.Count, clone);
            _configManager.Save();
            RenderPanels();
        }

        /// <summary>递归重新生成面板 Id，避免复制后 Id 冲突</summary>
        private static void RegeneratePanelIds(PanelItem p)
        {
            p.Id = Guid.NewGuid().ToString();
            if (p.ChildPanels != null)
                foreach (var c in p.ChildPanels) RegeneratePanelIds(c);
        }

        /// <summary>删除分组前弹出确认提示</summary>
        private void ConfirmRemoveGroup(PanelItem item)
        {
            var name = string.IsNullOrEmpty(item.Title) ? Framework.Lang.T("common.group") : item.Title;
            var count = item.ChildPanels?.Count ?? 0;
            var msg = count > 0
                ? Framework.Lang.TF("nativePanel.deleteGroupTheGroup", name, count)
                : Framework.Lang.TF("nativePanel.deleteGroupConfirmQuoted", name);
            if (ShowConfirmDialog(Framework.Lang.T("nativePanel.deleteGroup"), msg))
                RemovePanel(item);
        }

        /// <summary>主题风格确认弹框，返回 true 表示用户点击了“确定”</summary>
        private bool ShowConfirmDialog(string title, string message, string? okText = null, string? cancelText = null)
        {
            okText ??= Framework.Lang.T("common.ok");
            cancelText ??= Framework.Lang.T("common.cancel");
            var dialog = new Window
            {
                Title = title,
                Width = 340,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = Window.GetWindow(this),
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Background = (Brush)FindResource("BrushDialogBG"),
                Foreground = (Brush)FindResource("BrushTextMain")
            };
            dialog.SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(dialog, App.IsCurrentThemeLight());

            var root = new StackPanel { Margin = new Thickness(20) };
            root.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = message,
                FontSize = 13,
                Foreground = (Brush)FindResource("BrushTextMain"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 20)
            });

            bool result = false;
            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancelBtn = new Button
            {
                Content = cancelText, Width = 75, MinHeight = 30, Margin = new Thickness(0, 0, 10, 0),
                Style = (Style)FindResource("StandardButtonStyle"),
                IsCancel = true
            };
            cancelBtn.Click += (s, e) => dialog.Close();
            var okBtn = new Button
            {
                Content = okText, Width = 75, MinHeight = 30, IsDefault = true,
                Style = (Style)FindResource("StandardButtonStyle")
            };
            okBtn.Click += (s, e) => { result = true; dialog.Close(); };
            btnPanel.Children.Add(cancelBtn);
            btnPanel.Children.Add(okBtn);
            root.Children.Add(btnPanel);

            dialog.Content = root;
            dialog.ShowDialog();
            return result;
        }

        private UIElement BuildQuickGroupWidget(PanelItem item)
        {
            // 快捷项数据为面板自有（原 quickgroups.json 已一次性迁入面板），每个快捷项走行级存储
            item.QuickItems ??= new List<QuickItem>();

            var container = new StackPanel();
            _groupPanel = new StackPanel();
            container.Children.Add(_groupPanel);

            // 初始化 QuickGroupUIService（同窗口存在多个快捷面板时，
            // 释放上一个面板服务的计时器，避免泄漏）
            _quickGroupUIService?.StopWatchers();
            _quickGroupUIService = new QuickGroupUIService(_groupPanel);
            _quickGroupUIService.OwnerWindow = _mainWindow;
            _quickGroupUIService.OwnerWindowConfig = _currentWindowConfig;
            // 绑定模式下标题栏是面板调序拖拽手柄，编辑模式时显示移动光标（与其他卡片标题栏一致）
            _quickGroupUIService.IsEditMode = _isEditMode;

            // 分组删除时门面已移除对应面板，这里只需保存并重绘
            _quickGroupUIService.OnGroupDeleted = (gid) =>
            {
                _configManager?.Save();
                RenderPanels();
            };

            // 可调高包装内置到分组卡片内（标题栏固定、内容区限高滚动、手柄在卡片内底部、背景连贯），
            // 避免外层回退包装使手柄悬浮在卡片下方间隙中、固定高度时出现透明空隙；
            // 标记 wrapHandled 使 BuildPanelWidget/分组渲染跳过外层 WrapResizable
            _quickGroupUIService.ContentResizer = content => WrapQuickGroupContent(content, item);
            container.Uid = "wrapHandled";

            _quickGroupUIService.LoadSingleGroup(item.Id);
            return container;
        }

        /// <summary>快捷面板可调高：内容区包入限高宿主；编辑模式再在其下方追加拖拽手柄（均在分组卡片内）</summary>
        private UIElement WrapQuickGroupContent(UIElement content, PanelItem item)
        {
            // fillViewport:false —— 调高度时项保持自然高度，多余高度留白在卡片内。
            // 内容先包入垂直 StackPanel 缓冲层：StackPanel 永远按子元素期望高度摆放，
            // 即使限高宿主把内容区摆成 max(期望高, 视口高)（对齐语义实测不可靠），
            // UniformGrid 也只拿自然高度，行高不被均分拉大、图标/按钮之间不出现大空隙。
            var buffer = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
            buffer.Children.Add(content);
            var host = BuildResizableHost(buffer, item, fillViewport: false);
            // 快捷卡片内部不显示滚动条（保留滚轮滚动）：高度不足时不出现右侧竖条，避免卡片内视觉割裂
            host.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            if (!_isEditMode) return host;
            var stack = new StackPanel();
            stack.Children.Add(host);
            stack.Children.Add(CreateResizeGrip(host, item));
            return stack;
        }

        private UIElement BuildStickyNotesWidget(PanelItem item)
        {
            // 便签数据 per-panel 存储：新建/导入的卡片一律从空列表开始。
            // 旧版全局库（sticky-notes.json）已在升级后首次启动时由 WindowConfigManager.Load 一次性迁入遗留卡片，
            // 不能在此处再播种，否则导入分享得到的新卡片会被全局遗留数据污染
            item.StickyNotes ??= new List<StickyNote>();

            var container = new StackPanel();

            // 便签列表
            var notePanel = new StackPanel();
            container.Children.Add(notePanel);

            // 渲染便签（空列表时点击提示可直接添加）
            RefreshPanelStickyNotes(notePanel, item, AddNote);

            // 场景预热（Tier 1，见 Services/UiWarmup）：便签列表已经摆在用户眼前 → 大概率马上点开一条，
            // 用空闲优先级把预览宿主的初始化（实测 629-1046ms，主要是拉浏览器渲染进程）先做掉。
            // 登记动作也在这里：只有真的用到便签功能才预热，没这个卡片的用户不付代价
            Services.UiWarmup.RegisterScene("notes.preview", () =>
            {
                if (_stickyNotePanelDialog == null)
                    _stickyNotePanelDialog = new StickyNotePanel();
                return _mainWindow != null ? _stickyNotePanelDialog.WarmupAsync(_mainWindow) : Task.CompletedTask;
            });
            Services.UiWarmup.TriggerScene("notes.preview", Dispatcher);

            // 添加便签逻辑（用于 WrapWidget 的 onAddClick 回调）
            void AddNote()
            {
                // 新建便签不立即写入存储：输入内容或显式保存时才正式提交记录（避免留下空便签）
                var note = new StickyNote();
                OpenPanelStickyNoteEditor(note, notePanel, item, n => item.StickyNotes.Insert(0, n));
            }

            return WrapWidget(Framework.Lang.T("nativePanel.stickyNotes"), container, item, _isEditMode ? null : AddNote);
        }

        private UIElement BuildClipboardWidget(PanelItem item)
        {
            // 确保数据列表存在
            item.ClipboardItems ??= new List<ClipboardSavedItem>();

            var container = new StackPanel();

            // 已收藏列表
            if (item.ClipboardItems.Count == 0)
            {
                container.Children.Add(BuildEmptyAddTip(Framework.Lang.T("nativePanel.noFavoritesClickTo"), () => ShowClipboardPickDialog(item)));
            }
            else
            {
                foreach (var clip in item.ClipboardItems.OrderByDescending(c => c.SavedAt))
                {
                    var itemPanel = new DockPanel
                    {
                        Margin = new Thickness(0, 2, 0, 2),
                        Height = 24
                    };

                    // 右键菜单：删除收藏项（无需进入编辑模式）
                    var clipMenu = new ContextMenu();
                    var clipDelItem = new MenuItem { Header = Framework.Lang.T("common.delete") };
                    var capturedClip = clip;
                    clipDelItem.Click += (s, ev) =>
                    {
                        item.ClipboardItems.RemoveAll(c => c.Id == capturedClip.Id);
                        _configManager?.Save();
                        RenderPanels();
                    };
                    clipMenu.Items.Add(clipDelItem);
                    var clipHideMi = new MenuItem { Header = Framework.Lang.T("common.hideModuleFrame"), IsCheckable = true, IsChecked = item.HideFrame };
                    clipHideMi.Click += (s, ev) => { item.HideFrame = clipHideMi.IsChecked; _configManager?.Save(); RenderPanels(); };
                    clipMenu.Items.Add(clipHideMi);
                    itemPanel.ContextMenu = clipMenu;

                    // 删除按钮
                    var delBtn = new Button
                    {
                        Content = "✕", Width = 20, Height = 20, FontSize = FS(10),
                        Background = Brushes.Transparent,
                        Foreground = (Brush)FindResource("BrushTextMuted"),
                        BorderThickness = new Thickness(0), Padding = new Thickness(0),
                        Cursor = Cursors.Hand, ToolTip = Framework.Lang.T("common.delete"),
                        Visibility = Visibility.Collapsed
                    };
                    DockPanel.SetDock(delBtn, Dock.Right);
                    itemPanel.Children.Add(delBtn);

                    // 复制按钮
                    var copyBtn = new Button
                    {
                        Content = "⎘", Width = 20, Height = 20, FontSize = 12,
                        Background = Brushes.Transparent,
                        Foreground = (Brush)FindResource("BrushTextSec"),
                        BorderThickness = new Thickness(0), Padding = new Thickness(0),
                        Cursor = Cursors.Hand, ToolTip = Framework.Lang.T("common.copyToClipboard"),
                        Visibility = Visibility.Collapsed
                    };
                    DockPanel.SetDock(copyBtn, Dock.Right);
                    itemPanel.Children.Add(copyBtn);

                    // 内容预览
                    string displayText = clip.Content;
                    int newline = displayText.IndexOfAny(new char[] { '\n', '\r' });
                    if (newline >= 0) displayText = displayText.Substring(0, newline) + "…";
                    if (displayText.Length > 40) displayText = displayText.Substring(0, 40) + "…";

                    var preview = new Emoji.Wpf.TextBlock
                    {
                        Text = displayText,
                        FontSize = 11,
                        Foreground = (Brush)FindResource("BrushTextMain"),
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        ToolTip = clip.Content.Length > 200 ? clip.Content.Substring(0, 200) + "..." : clip.Content
                    };
                    itemPanel.Children.Add(preview);

                    // hover 显示按钮（删除按钮仅编辑模式，复制按钮始终可hover）；悬停进入时先记录外部前台窗口（点击会抢焦点，粘贴目标需在激活前捕获）
                    if (_isEditMode)
                    {
                        itemPanel.MouseEnter += (s, ev) => { CaptureExternalForeground(); delBtn.Visibility = Visibility.Visible; copyBtn.Visibility = Visibility.Visible; };
                        itemPanel.MouseLeave += (s, ev) => { delBtn.Visibility = Visibility.Collapsed; copyBtn.Visibility = Visibility.Collapsed; };
                    }
                    else
                    {
                        itemPanel.MouseEnter += (s, ev) => { CaptureExternalForeground(); copyBtn.Visibility = Visibility.Visible; };
                        itemPanel.MouseLeave += (s, ev) => { copyBtn.Visibility = Visibility.Collapsed; };
                    }

                    // 复制事件
                    string clipContent = clip.Content;
                    string clipType = clip.ContentType;
                    copyBtn.Click += (s, ev) =>
                    {
                        try
                        {
                            if (clipType == "File" && clipContent.Contains("\n"))
                            {
                                var sc = new StringCollection();
                                sc.AddRange(clipContent.Split('\n', StringSplitOptions.RemoveEmptyEntries));
                                Clipboard.SetFileDropList(sc);
                            }
                            else
                            {
                                Clipboard.SetText(clipContent);
                            }
                        }
                        catch { }
                        ev.Handled = true;
                    };

                    // 删除事件
                    string clipId = clip.Id;
                    delBtn.Click += (s, ev) =>
                    {
                        item.ClipboardItems.RemoveAll(c => c.Id == clipId);
                        _configManager?.Save();
                        RenderPanels();
                        ev.Handled = true;
                    };

                    // 点击整行：粘贴到进入侧边栏前的前台窗口焦点位置（复制/删除按钮点击已被 Button 标记 Handled，不会误触）
                    itemPanel.Background = Brushes.Transparent; // 整行可命中（无背景的空白区域不响应点击）
                    itemPanel.MouseLeftButtonUp += (s, ev) => PasteFavoriteToForeground(clipContent, clipType);

                    container.Children.Add(itemPanel);
                }
            }

            var favModule = WrapWidget(Framework.Lang.T("nativePanel.clipboardFavorites"), container, item, () => ShowClipboardPickDialog(item));

            // 拖拽收藏：从剪贴板历史弹窗拖条目到本卡片即添加收藏
            favModule.AllowDrop = true;
            favModule.DragOver += (s, e) =>
            {
                e.Effects = e.Data.GetDataPresent(ClipboardDragFormat) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            favModule.Drop += (s, e) =>
            {
                if (e.Data.GetData(ClipboardDragFormat) is ClipboardEntry entry)
                {
                    AddClipboardFavoriteFromEntry(item, entry);
                    e.Handled = true;
                }
            };
            return favModule;
        }

        /// <summary>进入侧边栏前的前台窗口：点击侧边栏会抢焦点，悬停进入时先记录外部窗口，作为收藏项点击粘贴的目标</summary>
        private IntPtr _lastExternalForeground = IntPtr.Zero;

        private void CaptureExternalForeground()
        {
            try
            {
                IntPtr fg = NativeMethods.GetForegroundWindow();
                if (fg == IntPtr.Zero) return;
                NativeMethods.GetWindowThreadProcessId(fg, out uint pid);
                if (pid == Environment.ProcessId) return; // 自身窗口不记录，保留上一次的外部窗口
                _lastExternalForeground = fg;
            }
            catch { }
        }

        /// <summary>点击收藏项：写入剪贴板 → 恢复进入侧边栏前的前台窗口 → 模拟 Ctrl+V 粘贴到其焦点位置（同语音输入 PasteTextToForeground 模式）</summary>
        private void PasteFavoriteToForeground(string content, string contentType)
        {
            // 图片类型收藏只存了描述文字（无像素数据），无内容可粘贴
            if (contentType == "Image") return;
            try
            {
                if (contentType == "File")
                {
                    var sc = new StringCollection();
                    sc.AddRange(content.Split('\n', StringSplitOptions.RemoveEmptyEntries));
                    Clipboard.SetFileDropList(sc);
                }
                else
                {
                    Clipboard.SetText(content);
                }
            }
            catch { return; }

            IntPtr fg = _lastExternalForeground;
            if (fg == IntPtr.Zero || !NativeMethods.IsWindow(fg)) return;
            NativeMethods.SetForegroundWindow(fg);
            // 等待前台切换完成后再发送 Ctrl+V（同 AdvancedActionService 粘贴的延时做法）
            _ = System.Threading.Tasks.Task.Delay(80).ContinueWith(_ =>
            {
                NativeMethods.keybd_event(NativeMethods.VK_CONTROL_KEY, 0, 0, UIntPtr.Zero);
                NativeMethods.keybd_event(NativeMethods.VK_V_KEY, 0, 0, UIntPtr.Zero);
                NativeMethods.keybd_event(NativeMethods.VK_V_KEY, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
                NativeMethods.keybd_event(NativeMethods.VK_CONTROL_KEY, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
            });
        }

        /// <summary>将剪贴板历史条目添加为收藏（与拾取对话框同一数据模型）</summary>
        private void AddClipboardFavoriteFromEntry(PanelItem item, ClipboardEntry entry)
        {
            item.ClipboardItems ??= new List<ClipboardSavedItem>();
            string type = entry.ContentType switch
            {
                ClipboardContentType.Image => "Image",
                ClipboardContentType.File => "File",
                _ => "Text"
            };
            string content = entry.Text;
            if (type == "File" && entry.FilePaths != null && entry.FilePaths.Count > 0)
                content = string.Join("\n", entry.FilePaths);
            if (string.IsNullOrWhiteSpace(content)) return;
            item.ClipboardItems.Add(new ClipboardSavedItem { Content = content, ContentType = type });
            _configManager?.Save();
            RenderPanels();
        }

        /// <summary>弹出对话框列出当前剪贴板内容与历史记录，支持多选后批量收藏</summary>
        private void ShowClipboardPickDialog(PanelItem item)
        {
            item.ClipboardItems ??= new List<ClipboardSavedItem>();

            var candidates = new List<ClipboardSavedItem>();
            var seen = new HashSet<string>();

            void AddCandidate(string content, string type)
            {
                if (string.IsNullOrWhiteSpace(content)) return;
                if (!seen.Add(type + "|" + content)) return;
                candidates.Add(new ClipboardSavedItem { Content = content, ContentType = type });
            }

            // 1. 当前系统剪贴板
            try
            {
                if (Clipboard.ContainsText())
                {
                    AddCandidate(Clipboard.GetText(), "Text");
                }
                else if (Clipboard.ContainsImage())
                {
                    var image = Clipboard.GetImage();
                    if (image != null)
                        AddCandidate(Framework.Lang.TF("nativePanel.imageX", image.PixelWidth, image.PixelHeight), "Image");
                }
                else if (Clipboard.ContainsFileDropList())
                {
                    var files = Clipboard.GetFileDropList();
                    AddCandidate(string.Join("\n", files.Cast<string>()), "File");
                }
            }
            catch { }

            // 2. 剪贴板历史记录
            EnsureClipboardServiceStarted();
            if (_clipboardService != null)
            {
                foreach (var entry in _clipboardService.ClipboardHistory)
                {
                    string type = entry.ContentType switch
                    {
                        ClipboardContentType.Image => "Image",
                        ClipboardContentType.File => "File",
                        _ => "Text"
                    };
                    string content = entry.Text;
                    if (type == "File" && entry.FilePaths != null && entry.FilePaths.Count > 0)
                        content = string.Join("\n", entry.FilePaths);
                    AddCandidate(content, type);
                }
            }

            var dialog = new ClipboardPickDialog(candidates) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() == true)
            {
                foreach (var sel in dialog.SelectedItems)
                {
                    item.ClipboardItems.Add(new ClipboardSavedItem
                    {
                        Content = sel.Content,
                        ContentType = sel.ContentType
                    });
                }
                _configManager?.Save();
                RenderPanels();
            }
        }

        private UIElement BuildSystemMonitorWidget(PanelItem item)
        {
            // 只展示系统指标：键盘敲击与鼠标移动计数不进卡片（底部状态栏已有常驻展示，
            // 卡片里再放一份属于重复信息且挤占 CPU/内存/网络的纵向空间）；钩子服务仍照常运行供状态栏取数
            var container = new StackPanel();
            CreateCpuPanel(container);
            CreateMemoryPanel(container);
            CreateNetworkPanel(container);
            return WrapWidget(Framework.Lang.T("nativePanel.systemInfo"), container, item);
        }

        private UIElement BuildUsageStatsWidget(PanelItem item)
        {
            var container = new StackPanel();
            var btn = new Button
            {
                Content = Framework.Lang.T("nativePanel.viewUsageStatistics"),
                Height = 28,
                Margin = new Thickness(0, 3, 0, 3),
                Cursor = Cursors.Hand
            };
            btn.Click += (s, e) => UsageStatsButton_Click(s, e);
            container.Children.Add(btn);

            var taskbarBtn = new Button
            {
                Content = Framework.Lang.T("nativePanel.taskbarMarker"),
                Height = 28,
                Margin = new Thickness(0, 3, 0, 3),
                Cursor = Cursors.Hand
            };
            taskbarBtn.Click += (s, e) => TaskbarOverlayButton_Click(s, e);
            container.Children.Add(taskbarBtn);

            return WrapWidget(Framework.Lang.T("nativePanel.usageStatistics"), container, item);
        }

        private UIElement BuildAIChatWidget(PanelItem item)
        {
            var btn = new Button
            {
                Content = Framework.Lang.T("nativePanel.openAiChat"),
                Height = 28,
                Margin = new Thickness(0, 3, 0, 3),
                Cursor = Cursors.Hand
            };
            btn.Click += (s, e) => AIChatButton_Click(s, e);
            return WrapWidget(Framework.Lang.T("nativePanel.aiChat"), btn, item);
        }

        /// <summary>
        /// 构建百度搜索卡片：标准 ModuleControl 外框（标题栏/下拉菜单/拖拽手柄），内容区为内嵌 WebView2 加载百度首页。
        /// 填充模式：内容区无滚动条，WebView 始终 100% 铺满卡片内容区（网页自带滚动）。
        /// </summary>
        private UIElement BuildWebBaiduWidget(PanelItem item)
        {
            var webView = new Microsoft.Web.WebView2.Wpf.WebView2();
            _panelWebViews.Add(webView);

            webView.Loaded += async (s, e) =>
            {
                // 重复附加（置顶切换/局部刷新）时不重复初始化与导航
                if (webView.Tag as string == "ready") return;
                try
                {
                    await webView.EnsureCoreWebView2Async(await SideDesk.Services.WebView2Shared.GetAsync());
                    webView.CoreWebView2.Navigate("https://www.baidu.com");
                    webView.Tag = "ready";
                }
                catch (Exception ex)
                {
                    Framework.RuntimeLog.Debug($"[WebBaidu] WebView2 init failed: {ex.Message}");
                }
            };

            return WrapWidget(Framework.Lang.T("nativePanel.baiduSearch"), webView, item, fillContent: true);
        }

        private UIElement BuildTodoWidget(PanelItem item)
        {
            item.TodoItems ??= new List<TodoItem>();

            var container = new StackPanel();

            // 待办列表：未完成在前，已完成在后
            foreach (var todo in item.TodoItems.OrderBy(t => t.IsDone))
            {
                container.Children.Add(CreateTodoRow(todo, item));
            }

            // 空列表提示：点击直接弹出添加待办对话框
            if (item.TodoItems.Count == 0)
                container.Children.Add(BuildEmptyAddTip(Framework.Lang.T("nativePanel.noTodosClickTo"), () => ShowTodoDialog(item)));

            if (item.SkipWrapper)
                return container;

            // 标题栏「+」弹出添加待办对话框
            return WrapWidget(Framework.Lang.T("common.todayTodos"), container, item, () => ShowTodoDialog(item));
        }

        #region 信号灯面板

        /// <summary>根据样式创建灯形状控件（lit 为考虑变量条件后的实际点亮状态）</summary>
        private FrameworkElement CreateLightShape(SignalLightItem light, bool lit)
        {
            var size = light.Size;
            var shape = light.LightStyle switch
            {
                "Square" => (System.Windows.Shapes.Shape)new System.Windows.Shapes.Rectangle
                {
                    Width = size, Height = size,
                    RadiusX = size * 0.15, RadiusY = size * 0.15
                },
                "Pixel" => new System.Windows.Shapes.Rectangle
                {
                    Width = size, Height = size,
                    RadiusX = 0, RadiusY = 0
                },
                _ => new System.Windows.Shapes.Ellipse
                {
                    Width = size, Height = size
                }
            };
            ApplyLightVisual(shape, light, lit);

            shape.Cursor = Cursors.Hand;
            shape.MouseLeftButtonUp += (s, e) =>
            {
                light.IsOn = !light.IsOn;
                _configManager?.Save();
                // 重新渲染整个面板
                if (shape.Parent is Panel parentPanel)
                {
                    // 通过重新调用 RenderPanels 来刷新
                    RenderPanels();
                }
            };

            var lightMenu = new ContextMenu();
            // 右键单个灯：编辑灯信息 / 删除该灯
            var detailMi = new MenuItem { Header = Framework.Lang.T("common.edit") };
            detailMi.Click += (s, e) =>
            {
                ShowSignalLightDetailDialog(light);
                _configManager?.Save();
                RenderPanels();
            };
            lightMenu.Items.Add(detailMi);
            var delLightMi = new MenuItem { Header = Framework.Lang.T("common.delete") };
            delLightMi.Click += (s, e) =>
            {
                var owner = FindSignalLightOwner(light);
                owner?.SignalLights?.Remove(light);
                _configManager?.Save();
                RenderPanels();
            };
            lightMenu.Items.Add(delLightMi);
            lightMenu.Items.Add(new Separator());
            var editMi = new MenuItem { Header = Framework.Lang.T("nativePanel.setSignalLight") };
            editMi.Click += (s, e) =>
            {
                var owner = FindSignalLightOwner(light);
                if (owner != null) ShowSignalLightEditDialog(owner);
            };
            lightMenu.Items.Add(editMi);
            shape.ContextMenu = lightMenu;

            return shape;
        }

        /// <summary>设置灯形状的点亮/熄灭视觉（填充色 + 发光）。
        /// 熄灭态不再用统一深灰，而是把灯的原色去掉白色分量后等比压暗，保留色相与饱和度，
        /// 使红/黄/绿在关闭时仍能一眼看出原本的颜色（只是明显更暗、无发光）。</summary>
        private static void ApplyLightVisual(System.Windows.Shapes.Shape shape, SignalLightItem light, bool lit)
        {
            var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(light.Color);
            if (lit)
            {
                shape.Fill = new SolidColorBrush(color);
                shape.Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = color,
                    BlurRadius = light.Size * 0.4,
                    ShadowDepth = 0,
                    Opacity = 0.7
                };
            }
            else
            {
                // 去白分量（min 通道归零）得到纯色相，再压暗到最大通道≈130：明显暗于点亮态（读作“熄灭”），但原色可辨
                int min = Math.Min(color.R, Math.Min(color.G, color.B));
                int r = color.R - min, g = color.G - min, b = color.B - min;
                int max = Math.Max(r, Math.Max(g, b));
                var dim = max <= 0
                    ? System.Windows.Media.Color.FromRgb((byte)(color.R * 0.4), (byte)(color.G * 0.4), (byte)(color.B * 0.4)) // 纯灰阶无色相：整体压暗，避免全黑丢层次
                    : System.Windows.Media.Color.FromRgb((byte)(r * (130.0 / max)), (byte)(g * (130.0 / max)), (byte)(b * (130.0 / max)));
                shape.Fill = new SolidColorBrush(dim);
                shape.Effect = null;
            }
        }

        /// <summary>判断单个信号灯条件是否满足：Op = 等于/大于/小于/不存在；EQ/GT/LT 在变量缺失时不满足</summary>
        private static bool SignalCondMet(SignalLightCondition c)
        {
            if (string.IsNullOrEmpty(c.VarKey)) return false;
            var src = Services.DataPollingService.Instance.FindItemByVarKey(c.VarKey);
            var missing = src == null || string.IsNullOrEmpty(src.Value) || src.Value == "--";
            if (string.Equals(c.Op, "MISSING", StringComparison.OrdinalIgnoreCase)) return missing;
            // 与上面的 missing 等价（MISSING 分支已在前面返回）：值缺失/为空/占位符 "--" 时不满足
            string rawValue = src?.Value ?? "";
            if (rawValue.Length == 0 || rawValue == "--") return false;
            var val = rawValue.Trim();
            var expect = (c.Value ?? "").Trim();
            if (string.Equals(c.Op, "GT", StringComparison.OrdinalIgnoreCase)
                || string.Equals(c.Op, "LT", StringComparison.OrdinalIgnoreCase))
            {
                // 数值比较优先（值文本中提取数字），非数值回退字符串序比较
                var a = ExtractNumber(val);
                var b = ExtractNumber(expect);
                var cmp = a != null && b != null
                    ? a.Value.CompareTo(b.Value)
                    : string.CompareOrdinal(val, expect);
                return string.Equals(c.Op, "GT", StringComparison.OrdinalIgnoreCase) ? cmp > 0 : cmp < 0;
            }
            return string.Equals(val, expect, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>从值文本提取数字（优先整串解析，否则取首个数字串），失败返回 null</summary>
        private static double? ExtractNumber(string s)
        {
            s = s.Trim();
            if (double.TryParse(s, out var d)) return d;
            var m = System.Text.RegularExpressions.Regex.Match(s, @"-?\d+(\.\d+)?");
            return m.Success && double.TryParse(m.Value, out var v) ? v : null;
        }

        /// <summary>条件组判定：OR 任一满足 / AND 全部满足（空组不满足）</summary>
        private static bool SignalCondsMet(List<SignalLightCondition>? conds, string mode)
        {
            if (conds == null || conds.Count == 0) return false;
            var and = string.Equals(mode, "AND", StringComparison.OrdinalIgnoreCase);
            foreach (var c in conds)
            {
                var met = SignalCondMet(c);
                if (and && !met) return false;
                if (!and && met) return true;
            }
            return and;
        }

        /// <summary>查找包含指定信号灯的 PanelItem（含子面板）</summary>
        private PanelItem? FindSignalLightOwner(SignalLightItem light)
        {
            if (_currentWindowConfig == null) return null;
            foreach (var panel in _currentWindowConfig.Panels)
            {
                if (panel.SignalLights != null && panel.SignalLights.Contains(light)) return panel;
                if (panel.ChildPanels != null)
                {
                    foreach (var child in panel.ChildPanels)
                        if (child.SignalLights != null && child.SignalLights.Contains(light)) return child;
                }
            }
            return null;
        }

        private UIElement BuildSignalLightWidget(PanelItem item)
        {
            item.SignalLights ??= new List<SignalLightItem>
            {
                new() { Color = "#FF4444", Size = 36, Icon = "", IsOn = true },
                new() { Color = "#FFAA00", Size = 36, Icon = "", IsOn = true },
                new() { Color = "#44CC44", Size = 36, Icon = "", IsOn = true }
            };

            var container = new StackPanel();
            var shapeRefs = new List<(SignalLightItem light, System.Windows.Shapes.Shape shape)>();
            DispatcherTimer? blinkTimer = null;

            // 闪烁相位：按各灯频率由系统时钟计算亮/灭半周期
            bool BlinkPhaseOn(SignalLightItem light)
            {
                var intervalMs = (long)(Math.Max(0.1, light.BlinkIntervalSeconds) * 1000);
                return Environment.TickCount64 / intervalMs % 2 == 0;
            }

            // 状态优先级：闪烁 > 关 > 开 > 手动 IsOn；变量值更新或闪烁计时触发时重算视觉
            void RefreshVisuals()
            {
                bool anyBlink = false;
                foreach (var (light, shape) in shapeRefs)
                {
                    bool lit;
                    if (SignalCondsMet(light.BlinkConditions, light.BlinkConditionMode)) { anyBlink = true; lit = BlinkPhaseOn(light); }
                    else if (SignalCondsMet(light.OffConditions, light.OffConditionMode)) lit = false;
                    else if (SignalCondsMet(light.OnConditions, light.OnConditionMode)) lit = true;
                    else lit = light.IsOn;
                    ApplyLightVisual(shape, light, lit);
                }
                if (anyBlink && blinkTimer == null)
                {
                    blinkTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
                    blinkTimer.Tick += (s, e) => RefreshVisuals();
                    blinkTimer.Start();
                }
                else if (!anyBlink && blinkTimer != null)
                {
                    blinkTimer.Stop();
                    blinkTimer = null;
                }
            }

            void RenderLights()
            {
                container.Children.Clear();
                shapeRefs.Clear();
                var hAlign = item.SignalLightAlignment switch
                {
                    "Left" => HorizontalAlignment.Left,
                    "Right" => HorizontalAlignment.Right,
                    _ => HorizontalAlignment.Center
                };
                var lightsPanel = item.SignalLightVertical
                    ? (Panel)new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = hAlign }
                    : new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = hAlign };

                foreach (var light in item.SignalLights)
                {
                    var lightContainer = new StackPanel
                    {
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(item.SignalLightSpacing, 4, item.SignalLightSpacing, 4)
                    };

                    // 图标（灯上方）
                    if (!string.IsNullOrEmpty(light.Icon))
                    {
                        var iconBlock = new Emoji.Wpf.TextBlock
                        {
                            Text = light.Icon,
                            FontSize = light.Size * 0.5,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Margin = new Thickness(0, 0, 0, 2)
                        };
                        lightContainer.Children.Add(iconBlock);
                    }

                    var shape = CreateLightShape(light, light.IsOn);
                    if (shape is System.Windows.Shapes.Shape s) shapeRefs.Add((light, s));
                    lightContainer.Children.Add(shape);
                    lightsPanel.Children.Add(lightContainer);
                }

                container.Children.Add(lightsPanel);
                RefreshVisuals();
            }

            RenderLights();

            // 变量值更新时重新评估灯状态；控件卸载时取消订阅、停表（RenderPanels 会重建 UI）
            Action<string, string> dataHandler = (id, val) => Dispatcher.InvokeAsync(() => RefreshVisuals());
            Services.DataPollingService.Instance.DataUpdated += dataHandler;

            // 定时监控（每 1 秒）：重算三态条件，保证变量缺失/未被轮询等场景也能及时激活状态
            var monitorTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            monitorTimer.Tick += (s, e) => RefreshVisuals();
            monitorTimer.Start();

            container.Unloaded += (s, e) =>
            {
                Services.DataPollingService.Instance.DataUpdated -= dataHandler;
                monitorTimer.Stop();
                blinkTimer?.Stop();
                blinkTimer = null;
            };

            // 每个信号灯卡片只有一组灯（单个 PanelItem 内记录多个灯），菜单项用“设置信号灯”更达意
            return WrapWidget(Framework.Lang.T("nativePanel.signalLight"), container, item, () => ShowSignalLightEditDialog(item), null, Framework.Lang.T("nativePanel.setSignalLight"));
        }

        private void ShowSignalLightEditDialog(PanelItem item)
        {
            item.SignalLights ??= new List<SignalLightItem>();

            var dialog = new Window
            {
                Title = Framework.Lang.T("nativePanel.setSignalLight"),
                Width = 400,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = Window.GetWindow(this),
                Background = (Brush)FindResource("BrushDialogBG"),
                Foreground = (Brush)FindResource("BrushTextMain"),
                ResizeMode = ResizeMode.NoResize
            };
            dialog.SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(dialog, App.IsCurrentThemeLight());

            var root = new StackPanel { Margin = new Thickness(20) };
            var textBoxStyle = (Style)FindResource("GlobalTextBoxStyle");
            var comboStyle = (Style)FindResource("GlobalComboBoxStyle");

            // 第一行：排列方向 + 灯样式
            var row1 = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            var orientLabel = new TextBlock { Text = Framework.Lang.T("nativePanel.arrangementDirection"), Width = 70, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(orientLabel, Dock.Left);
            row1.Children.Add(orientLabel);
            var orientCombo = new ComboBox { Style = comboStyle, Width = 100 };
            orientCombo.Items.Add(Framework.Lang.T("common.horizontal"));
            orientCombo.Items.Add(Framework.Lang.T("common.vertical"));
            orientCombo.SelectedIndex = item.SignalLightVertical ? 1 : 0;
            row1.Children.Add(orientCombo);

            // Dock.Right 先加控件（最右），再加标签（控件左边）
            var styleCombo = new ComboBox { Style = comboStyle, Width = 100 };
            styleCombo.Items.Add(Framework.Lang.T("settings.circle"));
            styleCombo.Items.Add(Framework.Lang.T("nativePanel.square"));
            styleCombo.Items.Add(Framework.Lang.T("common.px"));
            var firstLight = item.SignalLights.FirstOrDefault();
            styleCombo.SelectedIndex = firstLight?.LightStyle switch
            {
                "Square" => 1,
                "Pixel" => 2,
                _ => 0
            };
            DockPanel.SetDock(styleCombo, Dock.Right);
            row1.Children.Add(styleCombo);
            var styleLabel = new TextBlock { Text = Framework.Lang.T("nativePanel.lightStyle"), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(styleLabel, Dock.Right);
            row1.Children.Add(styleLabel);
            root.Children.Add(row1);

            // 第二行：大小 + 间距 + 对齐
            var row2 = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            var sizeLabel = new TextBlock { Text = Framework.Lang.T("nativePanel.lightSize"), Width = 70, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(sizeLabel, Dock.Left);
            row2.Children.Add(sizeLabel);
            var sizeBox = new TextBox { Text = firstLight?.Size.ToString() ?? "36", Style = textBoxStyle, Width = 70 };
            row2.Children.Add(sizeBox);

            // Dock.Right 从右到左：对齐控件 → 对齐标签 → 间距控件 → 间距标签
            var alignCombo = new ComboBox { Style = comboStyle, Width = 80 };
            alignCombo.Items.Add(Framework.Lang.T("nativePanel.left"));
            alignCombo.Items.Add(Framework.Lang.T("nativePanel.center"));
            alignCombo.Items.Add(Framework.Lang.T("nativePanel.right"));
            alignCombo.SelectedIndex = item.SignalLightAlignment switch
            {
                "Left" => 0,
                "Right" => 2,
                _ => 1
            };
            DockPanel.SetDock(alignCombo, Dock.Right);
            row2.Children.Add(alignCombo);

            var alignLabel = new TextBlock { Text = Framework.Lang.T("nativePanel.alignment"), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(alignLabel, Dock.Right);
            row2.Children.Add(alignLabel);

            var spacingBox = new TextBox { Text = item.SignalLightSpacing.ToString(), Style = textBoxStyle, Width = 50 };
            DockPanel.SetDock(spacingBox, Dock.Right);
            row2.Children.Add(spacingBox);

            var spacingLabel = new TextBlock { Text = Framework.Lang.T("nativePanel.spacing"), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(spacingLabel, Dock.Right);
            row2.Children.Add(spacingLabel);
            root.Children.Add(row2);

            // 灯列表
            var lightsStack = new StackPanel();
            void RenderEditList()
            {
                lightsStack.Children.Clear();
                for (int i = 0; i < item.SignalLights.Count; i++)
                {
                    int idx = i; // 闭包捕获
                    var light = item.SignalLights[i];
                    var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };

                    // 序号
                    var idxLabel = new TextBlock { Text = $"{i + 1}.", Width = 25, VerticalAlignment = VerticalAlignment.Center };
                    DockPanel.SetDock(idxLabel, Dock.Left);
                    row.Children.Add(idxLabel);

                    // 右侧按钮：编辑 + 删除（列表本身只读展示，点编辑进入灯详情窗口修改）
                    var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    var editBtn = new Button
                    {
                        Content = "✎", Width = 22, Height = 22, FontSize = FS(10),
                        Background = Brushes.Transparent,
                        Foreground = (Brush)FindResource("BrushTextSec"),
                        BorderThickness = new Thickness(0), Padding = new Thickness(0),
                        Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 4, 0),
                        ToolTip = Framework.Lang.T("common.edit")
                    };
                    editBtn.Click += (s, e) => { ShowSignalLightDetailDialog(light); RenderEditList(); };
                    rightBtns.Children.Add(editBtn);
                    var delBtn = new Button
                    {
                        Content = "✕", Width = 22, Height = 22, FontSize = FS(10),
                        Background = Brushes.Transparent,
                        Foreground = (Brush)FindResource("BrushTextMuted"),
                        BorderThickness = new Thickness(0), Padding = new Thickness(0),
                        Cursor = Cursors.Hand
                    };
                    delBtn.Click += (s, e) => { item.SignalLights.RemoveAt(idx); RenderEditList(); };
                    rightBtns.Children.Add(delBtn);
                    DockPanel.SetDock(rightBtns, Dock.Right);
                    row.Children.Add(rightBtns);

                    // 只读展示：色块 + 颜色值 + 大小 + 图标
                    var swatch = new System.Windows.Shapes.Ellipse
                    {
                        Width = 14, Height = 14,
                        Fill = TryParseLightBrush(light.Color),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 6, 0)
                    };
                    row.Children.Add(swatch);
                    var colorText = new TextBlock { Text = light.Color, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
                    row.Children.Add(colorText);
                    var sizeText = new TextBlock
                    {
                        Text = $"{Framework.Lang.T("nativePanel.size")}{light.Size:0.##}",
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = (Brush)FindResource("BrushTextSec"),
                        Margin = new Thickness(0, 0, 10, 0)
                    };
                    row.Children.Add(sizeText);
                    if (!string.IsNullOrEmpty(light.Icon))
                    {
                        var iconText = new Emoji.Wpf.TextBlock
                        {
                            Text = light.Icon,
                            VerticalAlignment = VerticalAlignment.Center,
                            Foreground = (Brush)FindResource("BrushTextSec")
                        };
                        row.Children.Add(iconText);
                    }

                    lightsStack.Children.Add(row);

                    // 右键行：编辑 / 删除（与右侧按钮等价）
                    var rowMenu = new ContextMenu();
                    var rowEditMi = new MenuItem { Header = Framework.Lang.T("common.edit") };
                    rowEditMi.Click += (s, e) => { ShowSignalLightDetailDialog(light); RenderEditList(); };
                    rowMenu.Items.Add(rowEditMi);
                    var rowDelMi = new MenuItem { Header = Framework.Lang.T("common.delete") };
                    rowDelMi.Click += (s, e) => { item.SignalLights.RemoveAt(idx); RenderEditList(); };
                    rowMenu.Items.Add(rowDelMi);
                    row.ContextMenu = rowMenu;
                }
            }
            RenderEditList();
            root.Children.Add(lightsStack);

            // 添加灯按钮
            var addBtn = new Button
            {
                Content = Framework.Lang.T("nativePanel.addLight"),
                Style = (Style)FindResource("StandardButtonStyle"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 4, 0, 16)
            };
            addBtn.Click += (s, e) =>
            {
                item.SignalLights.Add(new SignalLightItem { Color = "#FF4444", Size = 36, Icon = "", IsOn = true });
                RenderEditList();
            };
            root.Children.Add(addBtn);

            // 按钮
            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var okBtn = new Button { Content = Framework.Lang.T("common.ok"), Width = 70, Margin = new Thickness(0, 0, 10, 0), Style = (Style)FindResource("PrimaryButtonStyle") };
            var cancelBtn = new Button { Content = Framework.Lang.T("common.cancel"), Width = 70, Style = (Style)FindResource("StandardButtonStyle") };
            okBtn.Click += (s, e) =>
            {
                item.SignalLightVertical = orientCombo.SelectedIndex == 1;
                var newStyle = styleCombo.SelectedIndex switch
                {
                    1 => "Square",
                    2 => "Pixel",
                    _ => "Circle"
                };
                double newSize = 36;
                if (double.TryParse(sizeBox.Text.Trim(), out double parsedSize) && parsedSize > 0)
                    newSize = parsedSize;
                double newSpacing = 5;
                if (double.TryParse(spacingBox.Text.Trim(), out double parsedSpacing) && parsedSpacing >= 0)
                    newSpacing = parsedSpacing;
                item.SignalLightSpacing = newSpacing;
                item.SignalLightAlignment = alignCombo.SelectedIndex switch
                {
                    0 => "Left",
                    2 => "Right",
                    _ => "Center"
                };
                foreach (var light in item.SignalLights)
                {
                    light.LightStyle = newStyle;
                    light.Size = newSize;
                }
                _configManager?.Save();
                RenderPanels();
                dialog.Close();
            };
            cancelBtn.Click += (s, e) => dialog.Close();
            btnPanel.Children.Add(okBtn);
            btnPanel.Children.Add(cancelBtn);
            root.Children.Add(btnPanel);

            dialog.Content = root;
            dialog.ShowDialog();
        }

        /// <summary>灯详情编辑窗口：修改单个灯的颜色/大小/图标，点确定才写回</summary>
        private void ShowSignalLightDetailDialog(SignalLightItem light)
        {
            var dialog = new Window
            {
                Title = Framework.Lang.T("nativePanel.lightDetails"),
                Width = 500,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = Window.GetWindow(this),
                Background = (Brush)FindResource("BrushDialogBG"),
                Foreground = (Brush)FindResource("BrushTextMain"),
                ResizeMode = ResizeMode.NoResize
            };
            dialog.SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(dialog, App.IsCurrentThemeLight());

            var root = new StackPanel { Margin = new Thickness(20) };
            var textBoxStyle = (Style)FindResource("GlobalTextBoxStyle");
            var comboStyle = (Style)FindResource("GlobalComboBoxStyle");

            // 颜色（输入框 + 实时色块预览）
            var colorRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var colorLabel = new TextBlock { Text = Framework.Lang.T("common.color"), Width = 70, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(colorLabel, Dock.Left);
            colorRow.Children.Add(colorLabel);
            var swatch = new System.Windows.Shapes.Ellipse { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center, Fill = TryParseLightBrush(light.Color) };
            DockPanel.SetDock(swatch, Dock.Right);
            colorRow.Children.Add(swatch);
            var colorBox = new TextBox { Text = light.Color, Style = textBoxStyle };
            colorBox.TextChanged += (s, e) => swatch.Fill = TryParseLightBrush(colorBox.Text.Trim());
            colorRow.Children.Add(colorBox);
            root.Children.Add(colorRow);

            // 大小
            var sizeRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var sizeLabel = new TextBlock { Text = Framework.Lang.T("nativePanel.lightSize"), Width = 70, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(sizeLabel, Dock.Left);
            sizeRow.Children.Add(sizeLabel);
            var sizeBox = new TextBox { Text = light.Size.ToString(), Style = textBoxStyle, Width = 80 };
            sizeRow.Children.Add(sizeBox);
            root.Children.Add(sizeRow);

            // 图标
            var iconRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var iconLabel = new TextBlock { Text = Framework.Lang.T("common.iconLabel"), Width = 70, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(iconLabel, Dock.Left);
            iconRow.Children.Add(iconLabel);
            var iconBox = new TextBox { Text = light.Icon ?? "", Style = textBoxStyle };
            iconRow.Children.Add(iconBox);
            root.Children.Add(iconRow);

            // ===== 三态变量条件（开 / 关 / 闪烁）：满足任一条件即进入该状态 =====
            var varSources = CollectLightVarSources();

            UIElement BuildCondSection(string title, List<SignalLightCondition> conds, Func<string> getMode, Action<string> setMode)
            {
                var sec = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
                // 标题行：状态名 + 条件组合方式（OR 任一 / AND 全部）
                var headRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                var modeCombo = new ComboBox { Style = comboStyle, Width = 160 };
                modeCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("nativePanel.anyMatchTriggersOr"), Tag = "OR" });
                modeCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("nativePanel.allMustMatchAnd"), Tag = "AND" });
                modeCombo.SelectedIndex = string.Equals(getMode(), "AND", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                modeCombo.SelectionChanged += (s, e) => { if (modeCombo.SelectedItem is ComboBoxItem ci) setMode(ci.Tag as string ?? "OR"); };
                DockPanel.SetDock(modeCombo, Dock.Right);
                headRow.Children.Add(modeCombo);
                headRow.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
                sec.Children.Add(headRow);
                var rows = new StackPanel();
                void RenderRows()
                {
                    rows.Children.Clear();
                    for (int i = 0; i < conds.Count; i++)
                    {
                        int idx = i;
                        var c = conds[idx];
                        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };

                        var delBtn = new Button
                        {
                            Content = "✕", Width = 22, Height = 22, FontSize = FS(10),
                            Background = Brushes.Transparent,
                            Foreground = (Brush)FindResource("BrushTextMuted"),
                            BorderThickness = new Thickness(0), Padding = new Thickness(0),
                            Cursor = Cursors.Hand
                        };
                        delBtn.Click += (s, e) => { conds.RemoveAt(idx); RenderRows(); };
                        DockPanel.SetDock(delBtn, Dock.Right);
                        row.Children.Add(delBtn);

                        // 变量选择
                        var varCombo = new ComboBox { Style = comboStyle, Width = 170, Margin = new Thickness(0, 0, 6, 0) };
                        foreach (var d in varSources)
                            varCombo.Items.Add(new ComboBoxItem { Content = $"{d.VarKey}（{d.Label}）", Tag = d.VarKey });
                        for (int k = 0; k < varCombo.Items.Count; k++)
                        {
                            if (varCombo.Items[k] is ComboBoxItem ci0 && string.Equals(ci0.Tag as string, c.VarKey, StringComparison.OrdinalIgnoreCase))
                            { varCombo.SelectedIndex = k; break; }
                        }
                        varCombo.SelectionChanged += (s, e) => { if (varCombo.SelectedItem is ComboBoxItem ci) c.VarKey = ci.Tag as string ?? ""; };
                        row.Children.Add(varCombo);

                        // 比较操作符：等于 / 大于 / 小于 / 不存在
                        var opCombo = new ComboBox { Style = comboStyle, Width = 90, Margin = new Thickness(0, 0, 4, 0) };
                        opCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("common.equals"), Tag = "EQ" });
                        opCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("common.greater"), Tag = "GT" });
                        opCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("common.less"), Tag = "LT" });
                        opCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("common.missing"), Tag = "MISSING" });
                        opCombo.SelectedIndex = c.Op switch { "GT" => 1, "LT" => 2, "MISSING" => 3, _ => 0 };
                        row.Children.Add(opCombo);
                        var valBox = new TextBox { Text = c.Value, Style = textBoxStyle, Width = 70, Margin = new Thickness(0, 0, 6, 0) };
                        valBox.TextChanged += (s, e) => c.Value = valBox.Text.Trim();
                        row.Children.Add(valBox);

                        // 操作符为「不存在」时值无意义，禁用
                        void SyncEnabled()
                        {
                            valBox.IsEnabled = !string.Equals(c.Op, "MISSING", StringComparison.OrdinalIgnoreCase);
                        }
                        SyncEnabled();
                        opCombo.SelectionChanged += (s, e) =>
                        {
                            if (opCombo.SelectedItem is ComboBoxItem ci) c.Op = ci.Tag as string ?? "EQ";
                            SyncEnabled();
                        };

                        rows.Children.Add(row);
                    }
                }
                RenderRows();
                sec.Children.Add(rows);
                var addCondBtn = new Button
                {
                    Content = Framework.Lang.T("nativePanel.addCondition"),
                    Style = (Style)FindResource("StandardButtonStyle"),
                    Padding = new Thickness(8, 3, 8, 3),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 2, 0, 0)
                };
                addCondBtn.Click += (s, e) => { conds.Add(new SignalLightCondition()); RenderRows(); };
                sec.Children.Add(addCondBtn);
                return sec;
            }

            root.Children.Add(BuildCondSection(Framework.Lang.T("common.on"), light.OnConditions, () => light.OnConditionMode, m => light.OnConditionMode = m));
            root.Children.Add(BuildCondSection(Framework.Lang.T("common.off"), light.OffConditions, () => light.OffConditionMode, m => light.OffConditionMode = m));
            root.Children.Add(BuildCondSection(Framework.Lang.T("common.flash"), light.BlinkConditions, () => light.BlinkConditionMode, m => light.BlinkConditionMode = m));

            // 闪烁频率
            var freqRow = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
            var freqLabel = new TextBlock { Text = Framework.Lang.T("nativePanel.blinkIntervalSecCycle"), Width = 120, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(freqLabel, Dock.Left);
            freqRow.Children.Add(freqLabel);
            var freqBox = new TextBox { Text = light.BlinkIntervalSeconds.ToString(), Style = textBoxStyle, Width = 80 };
            freqBox.TextChanged += (s, e) => { if (double.TryParse(freqBox.Text.Trim(), out double fv) && fv >= 0.1) light.BlinkIntervalSeconds = fv; };
            freqRow.Children.Add(freqBox);
            root.Children.Add(freqRow);

            // 按钮
            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var okBtn = new Button { Content = Framework.Lang.T("common.ok"), Width = 70, Margin = new Thickness(0, 0, 10, 0), Style = (Style)FindResource("PrimaryButtonStyle") };
            var cancelBtn = new Button { Content = Framework.Lang.T("common.cancel"), Width = 70, Style = (Style)FindResource("StandardButtonStyle") };
            okBtn.Click += (s, e) =>
            {
                light.Color = colorBox.Text.Trim();
                if (double.TryParse(sizeBox.Text.Trim(), out double v) && v > 0) light.Size = v;
                light.Icon = iconBox.Text.Trim();
                dialog.Close();
            };
            cancelBtn.Click += (s, e) => dialog.Close();
            btnPanel.Children.Add(okBtn);
            btnPanel.Children.Add(cancelBtn);
            root.Children.Add(btnPanel);

            dialog.Content = root;
            dialog.ShowDialog();
        }

        /// <summary>解析 hex 颜色为画刷，解析失败回退灰色（用于列表色块展示）</summary>
        private static Brush TryParseLightBrush(string? hex)
        {
            try { return new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex ?? "")); }
            catch { return new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x88, 0x88, 0x88)); }
        }

        /// <summary>收集本地全部变量定义（面板数据项 + 后台数据项 + 变量集），按 VarKey 去重，供信号灯条件选择</summary>
        private List<DataDashboardItem> CollectLightVarSources()
        {
            var app = (App)Application.Current;
            var seen = new Dictionary<string, DataDashboardItem>(StringComparer.OrdinalIgnoreCase);
            void Collect(PanelItem p)
            {
                if (p.DashboardItems != null)
                {
                    foreach (var d in p.DashboardItems)
                        if (!string.IsNullOrEmpty(d.VarKey) && string.IsNullOrEmpty(d.RefVarKey))
                            seen.TryAdd(d.VarKey, d);
                }
                if (p.ChildPanels != null)
                    foreach (var cp in p.ChildPanels) Collect(cp);
            }
            foreach (var win in app.WindowConfigs.Windows)
                foreach (var p in win.Panels) Collect(p);
            foreach (var d in app.WindowConfigs.BackgroundDashboardItems)
                if (!string.IsNullOrEmpty(d.VarKey))
                    seen.TryAdd(d.VarKey, d);
            // 变量集（多变量聚合生成的新变量）同样可作为条件来源
            foreach (var d in Services.VariableSetService.Instance.GetItems())
                seen.TryAdd(d.VarKey!, d);
            return seen.Values.ToList();
        }

        #endregion

        private UIElement CreateTodoRow(TodoItem todo, PanelItem panelItem)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };

            // 勾选框（左侧）
            var check = new CheckBox
            {
                IsChecked = todo.IsDone,
                Style = (Style)FindResource("TodoCheckBoxStyle"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0)
            };
            DockPanel.SetDock(check, Dock.Left);
            row.Children.Add(check);

            // 闹钟图标（紧贴文字左侧；有任务时间时显示，鼠标悬停显示具体日期）
            if (todo.DueTime != null)
            {
                var remindText = todo.RemindBeforeMinutes < 0
                    ? ""
                    : (todo.RemindBeforeMinutes == 0 ? Framework.Lang.T("nativePanel.remindOnTime") : Framework.Lang.TF("nativePanel.minutesEarly", todo.RemindBeforeMinutes));
                var clock = new Emoji.Wpf.TextBlock
                {
                    Text = "\u23F0",
                    FontSize = 13,
                    Width = 18,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 0, 4, 0),
                    Cursor = Cursors.Hand,
                    ToolTip = $"{todo.DueTime.Value:yyyy-MM-dd HH:mm}{remindText}"
                };
                DockPanel.SetDock(clock, Dock.Left);
                row.Children.Add(clock);
            }

            // 文本（填充剩余空间；完成后加删除线并变灰）
            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };

            var textBlock = new Emoji.Wpf.TextBlock
            {
                Text = todo.Text,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = (Brush)FindResource(todo.IsDone ? "BrushTextMuted" : "BrushTextMain"),
                TextDecorations = todo.IsDone ? TextDecorations.Strikethrough : null
            };
            textStack.Children.Add(textBlock);

            // 单击查看详情
            textStack.MouseLeftButtonUp += (s, e) => ShowTodoDetail(todo, panelItem);
            textStack.ToolTip = Framework.Lang.TF("nativePanel.clickForDetails", todo.Text);
            row.Children.Add(textStack);

            check.Checked += (s, e) => { todo.IsDone = true; _configManager?.Save(); RenderPanels(); };
            check.Unchecked += (s, e) => { todo.IsDone = false; _configManager?.Save(); RenderPanels(); };

            // 右键菜单：删除
            var menu = new ContextMenu();
            var del = new MenuItem { Header = Framework.Lang.T("common.delete") };
            del.Click += (s, e) => { panelItem.TodoItems?.Remove(todo); _configManager?.Save(); RenderPanels(); };
            menu.Items.Add(del);
            var todoHideMi = new MenuItem { Header = Framework.Lang.T("common.hideModuleFrame"), IsCheckable = true, IsChecked = panelItem.HideFrame };
            todoHideMi.Click += (s, e) => { panelItem.HideFrame = todoHideMi.IsChecked; _configManager?.Save(); RenderPanels(); };
            menu.Items.Add(todoHideMi);
            row.ContextMenu = menu;

            return row;
        }

        /// <summary>弹出对话框添加新待办</summary>
        private void ShowTodoDialog(PanelItem panelItem)
        {
            panelItem.TodoItems ??= new List<TodoItem>();
            var dialog = new TodoDialog { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() == true)
            {
                panelItem.TodoItems.Add(dialog.Result);
                _configManager?.Save();
                RenderPanels();
            }
        }

        /// <summary>弹出对话框编辑已有待办</summary>
        private void EditTodo(TodoItem todo, PanelItem panelItem)
        {
            var dialog = new TodoDialog(todo) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() == true)
            {
                _configManager?.Save();
                RenderPanels();
            }
        }

        /// <summary>点击待办项时弹出详情窗口，展示完整内容；支持编辑和删除</summary>
        private void ShowTodoDetail(TodoItem todo, PanelItem panelItem)
        {
            var owner = Window.GetWindow(this);
            var detailWin = new Window
            {
                Title = Framework.Lang.T("nativePanel.todoDetails"),
                Width = 380,
                Height = 380,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                Owner = owner,
                Background = (Brush)FindResource("BrushDialogBG"),
                Foreground = (Brush)FindResource("BrushTextMain")
            };
            detailWin.SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(detailWin);

            var root = new StackPanel { Margin = new Thickness(20) };

            // 状态行
            var statusText = todo.IsDone ? Framework.Lang.T("nativePanel.completed") : Framework.Lang.T("nativePanel.pending");
            var statusBlock = new Emoji.Wpf.TextBlock
            {
                Text = statusText,
                FontSize = 13,
                Foreground = (Brush)FindResource("BrushTextMuted"),
                Margin = new Thickness(0, 0, 0, 10)
            };
            root.Children.Add(statusBlock);

            // 标题
            var titleHeader = new TextBlock { Text = Framework.Lang.T("common.title"), FontSize = 12, Foreground = (Brush)FindResource("BrushTextMuted"), Margin = new Thickness(0, 0, 0, 4) };
            root.Children.Add(titleHeader);
            var titleBlock = new Emoji.Wpf.TextBlock
            {
                Text = todo.Text,
                FontSize = FS(15),
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)FindResource("BrushTextMain"),
                Margin = new Thickness(0, 0, 0, 14)
            };
            root.Children.Add(titleBlock);

            // 详细内容
            var descHeader = new TextBlock { Text = Framework.Lang.T("todo.details"), FontSize = 12, Foreground = (Brush)FindResource("BrushTextMuted"), Margin = new Thickness(0, 0, 0, 4) };
            root.Children.Add(descHeader);
            var descScroll = new ScrollViewer
            {
                MaxHeight = 120,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = new Emoji.Wpf.TextBlock
                {
                    Text = string.IsNullOrEmpty(todo.Description) ? Framework.Lang.T("nativePanel.noDetails") : todo.Description,
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = string.IsNullOrEmpty(todo.Description)
                        ? (Brush)FindResource("BrushTextMuted")
                        : (Brush)FindResource("BrushTextMain"),
                    Opacity = string.IsNullOrEmpty(todo.Description) ? 0.6 : 1.0
                }
            };
            root.Children.Add(descScroll);

            // 时间信息
            if (todo.DueTime.HasValue)
            {
                var remindText = todo.RemindBeforeMinutes < 0
                    ? ""
                    : (todo.RemindBeforeMinutes == 0 ? Framework.Lang.T("nativePanel.remindOnTime") : Framework.Lang.TF("nativePanel.remindMinutesEarly", todo.RemindBeforeMinutes));
                var timeBlock = new Emoji.Wpf.TextBlock
                {
                    Text = Framework.Lang.TF("todo.taskTimeLine", todo.DueTime.Value, remindText),
                    FontSize = 12,
                    Foreground = (Brush)FindResource("BrushTextMuted"),
                    Margin = new Thickness(0, 14, 0, 0)
                };
                root.Children.Add(timeBlock);
            }

            // 创建时间
            var createdBlock = new TextBlock
            {
                Text = Framework.Lang.TF("nativePanel.created", todo.CreatedAt),
                FontSize = 12,
                Foreground = (Brush)FindResource("BrushTextMuted"),
                Margin = new Thickness(0, 6, 0, 0)
            };
            root.Children.Add(createdBlock);

            // 按钮区
            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 24, 0, 0) };

            var editBtn = new Button { Content = Framework.Lang.T("common.edit"), Width = 70, Margin = new Thickness(0, 0, 10, 0), Style = (Style)FindResource("StandardButtonStyle") };
            editBtn.Click += (s, e) =>
            {
                detailWin.Close();
                EditTodo(todo, panelItem);
            };
            btnPanel.Children.Add(editBtn);

            var closeBtn = new Button { Content = Framework.Lang.T("common.close"), Width = 70, IsCancel = true, Style = (Style)FindResource("StandardButtonStyle") };
            closeBtn.Click += (s, e) => detailWin.Close();
            btnPanel.Children.Add(closeBtn);

            root.Children.Add(btnPanel);
            detailWin.Content = root;
            detailWin.ShowDialog();
        }

        /// <summary>定时检查当前窗口的待办，到点（含提前量）时弹窗提醒</summary>
        private void TodoReminderTick(object? sender, EventArgs e)
        {
            if (_currentWindowConfig == null) return;
            var now = DateTime.Now;

            void Check(List<PanelItem> panels)
            {
                foreach (var p in panels)
                {
                    if (p.Type == PanelType.TodoList && p.TodoItems != null)
                    {
                        foreach (var todo in p.TodoItems)
                        {
                            if (todo.IsDone || todo.DueTime == null || todo.RemindBeforeMinutes < 0) continue;
                            if (todo.Reminded || _remindedTodoIds.Contains(todo.Id)) continue;
                            var remindAt = todo.DueTime.Value.AddMinutes(-todo.RemindBeforeMinutes);
                            if (now >= remindAt)
                            {
                                todo.Reminded = true;
                                _remindedTodoIds.Add(todo.Id);
                                _configManager?.Save();
                                MessageBox.Show(Framework.Lang.TF("todo.reminderText", todo.Text, todo.DueTime.Value),
                                    Framework.Lang.T("common.todayTodos"), MessageBoxButton.OK, MessageBoxImage.Information);
                            }
                        }
                    }
                    if (p.ChildPanels != null) Check(p.ChildPanels);
                }
            }
            Check(_currentWindowConfig.Panels);
        }

        private UIElement BuildTimerWidget(PanelItem item)
        {
            item.TimerItems ??= new List<TimerItem>();
        
            var container = new StackPanel();
        
            // 计时器列表
            foreach (var timer in item.TimerItems)
            {
                var timerCard = CreateTimerCard(timer, item);
                container.Children.Add(timerCard);
            }
        
            // 添加计时器逻辑（空状态点击与标题栏菜单共用）
            void AddTimer()
            {
                item.TimerItems.Add(new TimerItem());
                _configManager?.Save();
                RenderPanels();
            }

            // 空列表提示：点击直接添加计时器
            if (item.TimerItems.Count == 0)
                container.Children.Add(BuildEmptyAddTip(Framework.Lang.T("nativePanel.noTimersClickTo"), AddTimer));
        
            // 基于 ModuleControl 基础组件包装
            var module = CreateModuleControl(Framework.Lang.T("nativePanel.timer"), item);
            var addTimerMi = new MenuItem { Header = Framework.Lang.T("nativePanel.addTimer") };
            addTimerMi.Click += (s, e) => AddTimer();
            module.AddCustomMenuItem(addTimerMi);
            module.SetContent(container);
            return module;
        }

        // ==================== 图片轮播卡片 ====================

        /// <summary>加载指定目录下的图片文件路径列表</summary>
        private List<string> LoadCarouselImages(PanelItem item)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(item.CarouselFolder) || !System.IO.Directory.Exists(item.CarouselFolder))
                return result;
            var exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp" };
            try
            {
                var opt = item.CarouselIncludeSubfolders
                    ? System.IO.SearchOption.AllDirectories
                    : System.IO.SearchOption.TopDirectoryOnly;
                foreach (var f in System.IO.Directory.EnumerateFiles(item.CarouselFolder, "*.*", opt))
                {
                    if (exts.Contains(System.IO.Path.GetExtension(f)))
                        result.Add(f);
                }
                result.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch { }
            return result;
        }

        private UIElement BuildImageCarouselWidget(PanelItem item)
        {
            var images = LoadCarouselImages(item);
            int index = 0;
            var rnd = new Random();

            // 图片显示控件
            var image = new Image
            {
                Stretch = item.CarouselStretch switch
                {
                    "UniformToFill" => Stretch.UniformToFill,
                    "Fill" => Stretch.Fill,
                    _ => Stretch.Uniform
                },
                Cursor = Cursors.Hand
            };

            // 序号标签
            var infoLabel = new TextBlock
            {
                FontSize = FS(10),
                Foreground = Brushes.White,
                Background = new SolidColorBrush(Color.FromArgb(120, 0, 0, 0)),
                Padding = new Thickness(4, 1, 4, 1),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 4, 4)
            };

            // 空状态提示
            var emptyHint = new TextBlock
            {
                Text = Framework.Lang.T("nativePanel.carouselNoFolderHint"),
                TextAlignment = TextAlignment.Center,
                Foreground = (Brush)FindResource("BrushTextMuted"),
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var displayGrid = new Grid { Height = item.CarouselHeight, ClipToBounds = true };
            displayGrid.Children.Add(image);
            displayGrid.Children.Add(infoLabel);
            displayGrid.Children.Add(emptyHint);

            void ShowImage()
            {
                if (images.Count == 0)
                {
                    image.Source = null;
                    infoLabel.Visibility = Visibility.Collapsed;
                    emptyHint.Visibility = Visibility.Visible;
                    return;
                }
                emptyHint.Visibility = Visibility.Collapsed;
                if (index < 0) index = images.Count - 1;
                if (index >= images.Count) index = 0;
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(images[index]);
                    // 限制解码宽度，避免全分辨率解码占用大量内存（4K图片全解码≈33MB，600px≈仅 0.8MB）
                    bmp.DecodePixelWidth = 600;
                    bmp.EndInit();
                    bmp.Freeze();
                    image.Source = bmp;
                    infoLabel.Text = $"{index + 1}/{images.Count}";
                    infoLabel.Visibility = Visibility.Visible;
                }
                catch { image.Source = null; }
            }

            void Next()
            {
                if (images.Count == 0) return;
                if (item.CarouselRandom && images.Count > 1)
                {
                    int n; do { n = rnd.Next(images.Count); } while (n == index);
                    index = n;
                }
                else index = (index + 1) % images.Count;
                ShowImage();
            }

            void Prev()
            {
                if (images.Count == 0) return;
                index = (index - 1 + images.Count) % images.Count;
                ShowImage();
            }

            image.MouseLeftButtonUp += (s, e) => Next();
            ShowImage();

            // 自动播放定时器（非编辑模式、至少两张图）
            if (item.CarouselAutoPlay && !_isEditMode && images.Count > 1)
            {
                var playTimer = new DispatcherTimer(DispatcherPriority.Normal)
                {
                    Interval = TimeSpan.FromSeconds(Math.Max(1, item.CarouselIntervalSeconds))
                };
                playTimer.Tick += (s, e) => Next();
                playTimer.Start();
                // 面板重新渲染/窗口关闭导致控件卸载时停止，避免定时器泄漏
                displayGrid.Unloaded += (s, e) => playTimer.Stop();
            }

            // 基于 ModuleControl 基础组件包装
            var module = CreateModuleControl(Framework.Lang.T("nativePanel.imageCarousel"), item);
            var carouselSettingsMi = new MenuItem { Header = Framework.Lang.T("nativePanel.setFolderPlayRules") };
            carouselSettingsMi.Click += (s, e) => ShowCarouselSettingsDialog(item);
            module.AddCustomMenuItem(carouselSettingsMi);
            var prevMi = new MenuItem { Header = Framework.Lang.T("nativePanel.previous") };
            prevMi.Click += (s, e) => Prev();
            module.AddCustomMenuItem(prevMi);
            var nextMi = new MenuItem { Header = Framework.Lang.T("nativePanel.nextPicture") };
            nextMi.Click += (s, e) => Next();
            module.AddCustomMenuItem(nextMi);
            var playMi = new MenuItem { Header = item.CarouselAutoPlay ? Framework.Lang.T("nativePanel.pauseAutoplay") : Framework.Lang.T("nativePanel.startAutoplay") };
            playMi.Click += (s, e) => { item.CarouselAutoPlay = !item.CarouselAutoPlay; _configManager?.Save(); RenderPanels(); };
            module.AddCustomMenuItem(playMi);
            module.SetContent(displayGrid);
            return module;
        }

        /// <summary>图片轮播设置对话框：目录 + 播放规则</summary>
        private void ShowCarouselSettingsDialog(PanelItem item)
        {
            var dialog = new Window
            {
                Title = Framework.Lang.T("nativePanel.imageCarouselSettings"),
                Width = 380,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Background = (Brush)FindResource("BrushDialogBG"),
                Foreground = (Brush)FindResource("BrushTextMain"),
                Owner = Window.GetWindow(this)
            };
            dialog.SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(dialog);

            var root = new StackPanel { Margin = new Thickness(16) };
            TextBlock MakeLabel(string t) => new Emoji.Wpf.TextBlock
            {
                Text = t,
                Foreground = (Brush)FindResource("BrushTextMain"),
                Margin = new Thickness(0, 0, 0, 4)
            };

            // 图片目录
            root.Children.Add(MakeLabel(Framework.Lang.T("nativePanel.imageFolder")));
            var folderRow = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            var browseBtn = new Button { Content = Framework.Lang.T("common.browse"), Width = 60, Margin = new Thickness(8, 0, 0, 0), Style = (Style)Application.Current.FindResource("StandardButtonStyle") };
            DockPanel.SetDock(browseBtn, Dock.Right);
            var folderBox = new TextBox { Text = item.CarouselFolder ?? "", IsReadOnly = true, Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle") };
            browseBtn.Click += (s, e) =>
            {
                var fd = new Microsoft.Win32.OpenFolderDialog { Title = Framework.Lang.T("nativePanel.selectImageFolder") };
                if (!string.IsNullOrWhiteSpace(item.CarouselFolder) && System.IO.Directory.Exists(item.CarouselFolder))
                    fd.InitialDirectory = item.CarouselFolder;
                if (fd.ShowDialog() == true) folderBox.Text = fd.FolderName;
            };
            folderRow.Children.Add(browseBtn);
            folderRow.Children.Add(folderBox);
            root.Children.Add(folderRow);

            // 切换间隔
            root.Children.Add(MakeLabel(Framework.Lang.T("nativePanel.switchIntervalSeconds")));
            var intervalBox = new TextBox { Text = item.CarouselIntervalSeconds.ToString(), Margin = new Thickness(0, 0, 0, 12), Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle") };
            root.Children.Add(intervalBox);

            // 显示高度
            root.Children.Add(MakeLabel(Framework.Lang.T("nativePanel.displayHeightPx")));
            var heightBox = new TextBox { Text = ((int)item.CarouselHeight).ToString(), Margin = new Thickness(0, 0, 0, 12), Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle") };
            root.Children.Add(heightBox);

            // 播放顺序
            root.Children.Add(MakeLabel(Framework.Lang.T("nativePanel.playOrder")));
            var orderCombo = new ComboBox { Margin = new Thickness(0, 0, 0, 12), Style = (Style)Application.Current.FindResource("GlobalComboBoxStyle") };
            orderCombo.Items.Add(Framework.Lang.T("nativePanel.sequential"));
            orderCombo.Items.Add(Framework.Lang.T("nativePanel.shuffle"));
            orderCombo.SelectedIndex = item.CarouselRandom ? 1 : 0;
            root.Children.Add(orderCombo);

            // 填充方式
            root.Children.Add(MakeLabel(Framework.Lang.T("nativePanel.fillMode")));
            var fitCombo = new ComboBox { Margin = new Thickness(0, 0, 0, 12), Style = (Style)Application.Current.FindResource("GlobalComboBoxStyle") };
            fitCombo.Items.Add(Framework.Lang.T("nativePanel.fitShowFully"));
            fitCombo.Items.Add(Framework.Lang.T("nativePanel.fillCropToFill"));
            fitCombo.Items.Add(Framework.Lang.T("nativePanel.stretchDistortToFill"));
            fitCombo.SelectedIndex = item.CarouselStretch switch { "UniformToFill" => 1, "Fill" => 2, _ => 0 };
            root.Children.Add(fitCombo);

            // 开关项
            var subChk = new CheckBox { Content = Framework.Lang.T("nativePanel.includeSubfolders"), IsChecked = item.CarouselIncludeSubfolders, Foreground = (Brush)FindResource("BrushTextMain"), Margin = new Thickness(0, 0, 0, 8) };
            root.Children.Add(subChk);
            var autoChk = new CheckBox { Content = Framework.Lang.T("nativePanel.autoplay"), IsChecked = item.CarouselAutoPlay, Foreground = (Brush)FindResource("BrushTextMain"), Margin = new Thickness(0, 0, 0, 16) };
            root.Children.Add(autoChk);

            // 按钮
            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var okBtn = new Button { Content = Framework.Lang.T("common.ok"), Width = 70, Margin = new Thickness(0, 0, 10, 0), Style = (Style)Application.Current.FindResource("PrimaryButtonStyle") };
            var cancelBtn = new Button { Content = Framework.Lang.T("common.cancel"), Width = 70, Style = (Style)Application.Current.FindResource("StandardButtonStyle") };
            okBtn.Click += (s, e) =>
            {
                item.CarouselFolder = string.IsNullOrWhiteSpace(folderBox.Text) ? null : folderBox.Text;
                if (int.TryParse(intervalBox.Text, out var iv) && iv >= 1) item.CarouselIntervalSeconds = iv;
                if (double.TryParse(heightBox.Text, out var h) && h >= 40 && h <= 800) item.CarouselHeight = h;
                item.CarouselRandom = orderCombo.SelectedIndex == 1;
                item.CarouselStretch = fitCombo.SelectedIndex switch { 1 => "UniformToFill", 2 => "Fill", _ => "Uniform" };
                item.CarouselIncludeSubfolders = subChk.IsChecked ?? false;
                item.CarouselAutoPlay = autoChk.IsChecked ?? true;
                _configManager?.Save();
                RenderPanels();
                dialog.DialogResult = true;
            };
            cancelBtn.Click += (s, e) => dialog.DialogResult = false;
            btnPanel.Children.Add(okBtn);
            btnPanel.Children.Add(cancelBtn);
            root.Children.Add(btnPanel);

            dialog.Content = root;
            dialog.ShowDialog();
        }

        private Border CreateTimerCard(TimerItem timer, PanelItem panelItem)
        {
            var card = new Border
            {
                Margin = new Thickness(0, 0, 0, 3),
                Padding = new Thickness(3),
                Background = (Brush)FindResource("BrushBG"),
                BorderBrush = (Brush)FindResource("BrushBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = Services.ThemeTokens.Radius(4)
            };

            // 右键菜单：计时器级 + 卡片级操作
            var cardMenu = new ContextMenu();
            var editMenuItem = new MenuItem { Header = Framework.Lang.T("common.edit") };
            editMenuItem.Click += (s, e) => ShowTimerEditDialog(timer, panelItem);
            cardMenu.Items.Add(editMenuItem);
            var deleteMenuItem = new MenuItem { Header = Framework.Lang.T("nativePanel.deleteTimer") };
            deleteMenuItem.Click += (s, e) => DeleteTimer(timer, panelItem);
            cardMenu.Items.Add(deleteMenuItem);
            cardMenu.Items.Add(new Separator());
            cardMenu.Items.Add(BuildSettingsMenuItem(panelItem, Framework.Lang.T("nativePanel.timer")));
            var cardHideMi = new MenuItem { Header = Framework.Lang.T("common.hideModuleFrame"), IsCheckable = true, IsChecked = panelItem.HideFrame };
            cardHideMi.Click += (s, e) => { panelItem.HideFrame = cardHideMi.IsChecked; _configManager?.Save(); RenderPanels(); };
            cardMenu.Items.Add(cardHideMi);
            cardMenu.Items.Add(BuildPinMenuItem(panelItem));
            var cardDelModuleMi = new MenuItem { Header = Framework.Lang.T("nativePanel.deleteModule") };
            cardDelModuleMi.Click += (s, e) => RemovePanel(panelItem);
            cardMenu.Items.Add(cardDelModuleMi);
            card.ContextMenu = cardMenu;

            var mainStack = new StackPanel();

            // 时间显示（先声明，供 toggleBtn 的点击事件引用）
            var timeDisplay = new Emoji.Wpf.TextBlock
            {
                Text = FormatTimeSpan(timer.GetElapsed()),
                FontSize = FS(24),
                FontWeight = FontWeights.Bold,
                FontFamily = new FontFamily("Consolas"),
                Foreground = timer.IsRunning ? (Brush)FindResource("BrushAccent") : (Brush)FindResource("BrushTextMain"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 3, 0, 3)
            };
            // 用 Viewbox 包裹实现自适应缩放：时间超长时自动缩小字号以完整显示
            var timeBox = new Viewbox
            {
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Child = timeDisplay
            };

            // 标题行：名称 + 开始/停止圆钮 + 编辑按钮
            var headerPanel = new DockPanel();
            
            var nameBlock = new Emoji.Wpf.TextBlock
            {
                Text = timer.Name,
                FontWeight = FontWeights.Bold,
                FontSize = 13,
                Foreground = (Brush)FindResource("BrushTextMain"),
                VerticalAlignment = VerticalAlignment.Center
            };

            // 开始/停止圆钮（放在标题右侧）
            // 默认按钮模板的背景是矩形且不会被外层 Border 裁剪，故自定义圆形模板让背景真正圆角
            var toggleBtn = new Button
            {
                Content = timer.IsRunning ? BuildStopIcon() : BuildPlayIcon(),
                Width = 22,
                Height = 22,
                FontSize = FS(10),
                Background = timer.IsRunning ? Brushes.IndianRed : new SolidColorBrush(Color.FromRgb(52, 152, 219)),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Padding = new Thickness(0),
                Template = BuildCircleButtonTemplate()
            };
            DockPanel.SetDock(toggleBtn, Dock.Right);

            // 如果计时器正在运行，启动更新
            if (timer.IsRunning)
            {
                StartTimerUpdate(timer, timeDisplay, panelItem, toggleBtn, card);
            }

            toggleBtn.Click += (s, e) =>
            {
                if (!timer.IsRunning)
                {
                    timer.IsRunning = true;
                    timer.StartTime = DateTime.Now;
                    _configManager?.Save();
                    StartTimerUpdate(timer, timeDisplay, panelItem, toggleBtn, card);
                    toggleBtn.Content = BuildStopIcon();
                    toggleBtn.Background = Brushes.IndianRed;
                }
                else
                {
                    TimeSpan segment = TimeSpan.Zero;
                    if (timer.StartTime.HasValue)
                    {
                        segment = DateTime.Now - timer.StartTime.Value;
                        timer.ElapsedTime += segment;
                    }
                    timer.IsRunning = false;
                    timer.StartTime = null;
                    AccumulateToDailyRecord(timer);
                    // 勾选「记录到每日活跃」时：把本次时段时长（分钟）按计时器名称写入每日活跃数据
                    if (timer.StoreToDailyActivity && segment.TotalSeconds > 0)
                        WriteTimerToDailyActivity(timer, segment);
                    _configManager?.Save();
                    RenderPanels();
                }
            };

            // 编辑按钮
            var editBtn = new Button
            {
                Content = "✏",
                Width = 24,
                Height = 24,
                FontSize = 12,
                Background = Brushes.Transparent,
                Foreground = (Brush)FindResource("BrushTextMuted"),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Visibility = _isEditMode ? Visibility.Visible : Visibility.Collapsed
            };
            DockPanel.SetDock(editBtn, Dock.Right);
            editBtn.Click += (s, e) => ShowTimerEditDialog(timer, panelItem);

            headerPanel.Children.Add(editBtn);
            headerPanel.Children.Add(toggleBtn);
            headerPanel.Children.Add(nameBlock);

            mainStack.Children.Add(headerPanel);
            mainStack.Children.Add(timeBox);

            // 今日统计
            var today = DateTime.Now.ToString("yyyy-MM-dd");
            if (timer.DailyRecords.TryGetValue(today, out int todaySeconds) && todaySeconds > 0)
            {
                var todayStat = new Emoji.Wpf.TextBlock
                {
                    Text = Framework.Lang.TF("nativePanel.todayTotal", FormatTimeSpan(TimeSpan.FromSeconds(todaySeconds))),
                    FontSize = 11,
                    Foreground = (Brush)FindResource("BrushTextMuted"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 4, 0, 0)
                };
                mainStack.Children.Add(todayStat);
            }

            card.Child = mainStack;
            return card;
        }

        /// <summary>圆形按钮模板：默认按钮模板背景为矩形无法圆角，自定义带 CornerRadius 的模板</summary>
        private static ControlTemplate BuildCircleButtonTemplate()
        {
            var template = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);
            template.VisualTree = border;
            return template;
        }

        /// <summary>播放图标：白色右指三角形。三角形质心在包围盒中心左侧 4/3px（平底边在左、尖端在右），
        /// 放包围盒居中后视觉仍偏左，故用 RenderTransform 右移该偏移量实现光学居中。</summary>
        private static UIElement BuildPlayIcon()
        {
            return new System.Windows.Shapes.Polygon
            {
                Points = new PointCollection { new Point(0, 0), new Point(0, 10), new Point(8, 5) },
                Fill = Brushes.White,
                Width = 8,
                Height = 10,
                RenderTransform = new TranslateTransform(1.33, 0)
            };
        }

        /// <summary>停止图标：白色方块（用几何形状代替字符，确保圆钮内精确居中）</summary>
        private static UIElement BuildStopIcon()
        {
            return new System.Windows.Shapes.Rectangle
            {
                Width = 8,
                Height = 8,
                Fill = Brushes.White
            };
        }

        /// <summary>
        /// 删除指定计时器；若删除后卡片为空，询问是否删除整个计时器卡片。
        /// 供编辑模式的✕按钮与右键菜单共用。
        /// </summary>
        private void DeleteTimer(TimerItem timer, PanelItem panelItem)
        {
            if (panelItem.TimerItems == null) return;
            if (!panelItem.TimerItems.Remove(timer)) return;
            _configManager?.Save();

            // 如果删除后没有计时器了，询问是否删除整个卡片
            if (panelItem.TimerItems.Count == 0)
            {
                var result = MessageBox.Show(
                    Framework.Lang.T("nativePanel.deleteEmptyTimerModuleConfirm"),
                    Framework.Lang.T("common.confirm"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (result == MessageBoxResult.Yes && _currentWindowConfig != null)
                {
                    _currentWindowConfig.Panels.Remove(panelItem);
                    _configManager?.Save();
                }
            }

            RenderPanels();
        }

        private void StartTimerUpdate(TimerItem timer, TextBlock timeDisplay, PanelItem panelItem, Button toggleBtn, FrameworkElement? lifecycleOwner = null)
        {
            var dispatcherTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            
            dispatcherTimer.Tick += (s, e) =>
            {
                if (!timer.IsRunning || timer.StartTime == null)
                {
                    dispatcherTimer.Stop();
                    return;
                }

                timer.ElapsedTime = DateTime.Now - timer.StartTime.Value;
                timeDisplay.Text = FormatTimeSpan(timer.ElapsedTime);
                // 不再在到达预设时长时弹窗提醒/自动停止，计时器持续计时直到手动停止
            };

            dispatcherTimer.Start();

            // 控件卸载时停止定时器，避免 DispatcherTimer 泄漏（保持整棵 UI 树存活）
            if (lifecycleOwner != null)
                lifecycleOwner.Unloaded += (s, e) => dispatcherTimer.Stop();
        }

        private void AccumulateToDailyRecord(TimerItem timer)
        {
            var today = DateTime.Now.ToString("yyyy-MM-dd");
            var secondsToAdd = (int)timer.ElapsedTime.TotalSeconds;
            
            if (timer.DailyRecords.ContainsKey(today))
            {
                timer.DailyRecords[today] += secondsToAdd;
            }
            else
            {
                timer.DailyRecords[today] = secondsToAdd;
            }

            // 不清零，保留当前时间显示，方便继续累加
            // 用户可以选择继续点击开始按钮继续计时
        }

        /// <summary>
        /// 将计时器本次时段时长写入「每日活跃」数据（服务端）：类型=计时器名称，数值=分钟。
        /// 作用域跟随当前窗口（团队=CorpId，个人=null）。未登录/后端不可达时静默失败。
        /// </summary>
        private void WriteTimerToDailyActivity(TimerItem timer, TimeSpan segment)
        {
            string type = string.IsNullOrWhiteSpace(timer.Name) ? Framework.Lang.T("common.timer") : timer.Name.Trim();
            string? corpId = _currentWindowConfig?.OwnerType == "team" ? _currentWindowConfig?.CorpId : null;
            _ = Services.DailyActivityService.Instance.AddAsync(corpId, type, DateTime.Now, segment.TotalMinutes);
        }

        private void ShowTimerEditDialog(TimerItem timer, PanelItem panelItem)
        {
            var dialog = new Window
            {
                Title = Framework.Lang.T("nativePanel.editTimer"),
                Width = 350,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = _mainWindow,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Background = (Brush)FindResource("BrushDialogBG"),
                Foreground = (Brush)FindResource("BrushTextMain")
            };
            // 标题栏跟随当前主题（深色模式下的 DWM 标题栏）
            dialog.SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(dialog);

            var mainPanel = new StackPanel { Margin = new Thickness(20) };

            // 名称
            mainPanel.Children.Add(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("common.nameLabel"), Margin = new Thickness(0, 0, 0, 5), Foreground = (Brush)FindResource("BrushTextMain") });
            var nameBox = new TextBox { Text = timer.Name, Margin = new Thickness(0, 0, 0, 15), Style = (Style)FindResource("GlobalTextBoxStyle") };
            mainPanel.Children.Add(nameBox);

            // 超时时间
            mainPanel.Children.Add(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.maxDurationSeconds"), Margin = new Thickness(0, 0, 0, 5), Foreground = (Brush)FindResource("BrushTextMain") });
            var timeoutBox = new TextBox { Text = timer.TimeoutSeconds.ToString(), Margin = new Thickness(0, 0, 0, 15), Style = (Style)FindResource("GlobalTextBoxStyle") };
            mainPanel.Children.Add(timeoutBox);

            // 记录到每日活跃（按计时器名称累计时长）
            var storeChk = new CheckBox
            {
                Content = Framework.Lang.T("nativePanel.timerStoreToDailyActivity"),
                IsChecked = timer.StoreToDailyActivity,
                Style = (Style)FindResource("DarkCheckBoxStyle"),
                Margin = new Thickness(0, 0, 0, 15)
            };
            mainPanel.Children.Add(storeChk);

            // 按钮
            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            
            var saveBtn = new Button
            {
                Content = Framework.Lang.T("common.save"),
                Width = 80,
                Margin = new Thickness(0, 0, 8, 0),
                Style = (Style)FindResource("PrimaryButtonStyle")
            };
            saveBtn.Click += (s, e) =>
            {
                timer.Name = string.IsNullOrWhiteSpace(nameBox.Text) ? Framework.Lang.T("common.timer") : nameBox.Text;
                if (int.TryParse(timeoutBox.Text, out int timeout) && timeout > 0)
                {
                    timer.TimeoutSeconds = timeout;
                }
                timer.StoreToDailyActivity = storeChk.IsChecked == true;
                _configManager?.Save();
                RenderPanels();
                dialog.Close();
            };

            var cancelBtn = new Button
            {
                Content = Framework.Lang.T("common.cancel"),
                Width = 80,
                Style = (Style)FindResource("StandardButtonStyle")
            };
            cancelBtn.Click += (s, e) => dialog.Close();

            btnPanel.Children.Add(saveBtn);
            btnPanel.Children.Add(cancelBtn);
            mainPanel.Children.Add(btnPanel);

            dialog.Content = mainPanel;
            dialog.ShowDialog();
        }

        private string FormatTimeSpan(TimeSpan ts)
        {
            if (ts.TotalHours >= 1)
                return $"{ts.Hours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}";
            return $"{ts.Minutes:D2}:{ts.Seconds:D2}";
        }

        private UIElement BuildFileAreaWidget(PanelItem item)
        {
            item.FileItems ??= new List<FileAreaItem>();

            // 用 Grid 作为内容容器，使其唯一子项（文件列表/拖拽区）在固定高度时可垂直擑满
            var container = new Grid();

            // 拖拽事件处理委托
            Panel? fileAreaListContainer = null; // 稍后赋值，用于检测落点是否在目录项上

            // 判断拖放位置是否在某个目录项上
            bool IsDropOverFolderItem(DragEventArgs e)
            {
                if (fileAreaListContainer == null) return false;
                try
                {
                    var pt = e.GetPosition(fileAreaListContainer);
                    var hit = VisualTreeHelper.HitTest(fileAreaListContainer, pt);
                    if (hit == null) return false;
                    var dep = hit.VisualHit;
                    while (dep != null && dep != fileAreaListContainer)
                    {
                        if (dep is FrameworkElement fe)
                        {
                            // 检查 Tag 是否标记为文件夹项
                            if (fe.Tag is string t && t == "__folder__") return true;
                            // 检查 DataContext
                            if (fe.DataContext is FileAreaItem fai && fai.IsFolder) return true;
                        }
                        dep = VisualTreeHelper.GetParent(dep);
                    }
                }
                catch { }
                return false;
            }

            void HandleFileDragEnter(object sender, DragEventArgs e, Border zone)
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    // 如果落在目录项上，不处理（让目录项自己处理）
                    if (IsDropOverFolderItem(e)) return;
                    e.Effects = DragDropEffects.Copy;
                    zone.BorderBrush = (Brush)FindResource("BrushAccent");
                }
                e.Handled = true;
            }
            void HandleFileDragLeave(object sender, DragEventArgs e, Border zone)
            {
                zone.BorderBrush = (Brush)FindResource("BrushBorder");
            }
            void HandleFileDrop(object sender, DragEventArgs e)
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    // 如果落在目录项上，不添加到列表（由目录项的 HandleDropOnFolder 处理）
                    if (IsDropOverFolderItem(e))
                    {
                        e.Handled = true;
                        return;
                    }
                    var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                    foreach (var path in files)
                    {
                        var isDir = System.IO.Directory.Exists(path);
                        item.FileItems!.Add(new FileAreaItem
                        {
                            Path = path,
                            Name = System.IO.Path.GetFileName(path),
                            IsFolder = isDir
                        });
                    }
                    _configManager?.Save();
                    RenderPanels();
                    // 截止事件冒泡：文件已落入文件区，阻止继续传递到底层窗口（MainWindow.Window_Drop），
                    // 避免重复弹出 FileDropDialog。仅当文件未被文件区接收时，底层窗口才会弹窗提示用户。
                    e.Handled = true;
                }
            }

            // 拖拽区域
            var dropZone = new Border
            {
                MinHeight = 40,
                Margin = new Thickness(0, 0, 0, 5),
                BorderBrush = (Brush)FindResource("BrushBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = Services.ThemeTokens.Radius(3),
                AllowDrop = true,
                Background = Brushes.Transparent
            };

            dropZone.DragEnter += (s, e) => HandleFileDragEnter(s, e, dropZone);
            dropZone.DragLeave += (s, e) => HandleFileDragLeave(s, e, dropZone);
            dropZone.Drop += (s, e) => { dropZone.BorderBrush = (Brush)FindResource("BrushBorder"); HandleFileDrop(s, e); };

            if (item.FileAreaLayout == "Popup")
            {
                // ===== 弹出显示布局：仅显示一个文件夹图标+label，点击弹出浮层列出所有文件项 =====
                // 弹出布局本质紧凑，直接清除固定高度设置，使其随内容自动缩放
                if (item.PanelHeight.HasValue)
                {
                    item.PanelHeight = null;
                    _configManager?.Save();
                }
                container.Children.Add(BuildFileAreaPopupContent(item));
            }
            else if (item.FileItems.Count == 0)
            {
                dropZone.Child = new Emoji.Wpf.TextBlock
                {
                    Text = Framework.Lang.T("nativePanel.dragFilesHere"),
                    Foreground = (Brush)FindResource("BrushTextMuted"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 8, 0, 8),
                    FontSize = 12,
                    Opacity = 0.6
                };
                container.Children.Add(dropZone);
            }
            else
            {
                // 文件列表（支持多种布局 + 拖拽）
                var listBorder = new Border
                {
                    AllowDrop = true,
                    Background = Brushes.Transparent,
                    BorderBrush = (Brush)FindResource("BrushBorder"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = Services.ThemeTokens.Radius(3),
                    Padding = new Thickness(4)
                };

                listBorder.DragEnter += (s, e) => HandleFileDragEnter(s, e, listBorder);
                listBorder.DragOver += (s, e) =>
                {
                    if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    {
                        // 如果拖在目录项上，不设置 Effects（让目录项自己的 DragOver 处理）
                        if (!IsDropOverFolderItem(e))
                        {
                            e.Effects = DragDropEffects.Copy;
                        }
                    }
                    e.Handled = true;
                };
                listBorder.DragLeave += (s, e) => HandleFileDragLeave(s, e, listBorder);
                listBorder.Drop += (s, e) => { listBorder.BorderBrush = (Brush)FindResource("BrushBorder"); HandleFileDrop(s, e); };

                Panel listContainer;
                bool isIconLayout = item.FileAreaLayout == "LargeIcons" || item.FileAreaLayout == "SmallIcons";
                int cols = Math.Clamp(item.FileAreaColumns, 1, 4);

                if (isIconLayout)
                {
                    // UniformGrid 按用户选择的列数分列：项撑满单元格并在其中水平居中（WrapPanel 整体左对齐无法居中）
                    listContainer = new UniformGrid { Columns = cols };
                }
                else if (cols > 1)
                {
                    var grid = new UniformGrid { Columns = cols };
                    listContainer = grid;
                }
                else
                {
                    var sp = new StackPanel();
                    listContainer = sp;
                }

                listBorder.Child = listContainer;
                fileAreaListContainer = listContainer; // 供 IsDropOverFolderItem 使用

                foreach (var fileItem in item.FileItems.OrderByDescending(f => f.AddedAt))
                {
                    string filePath = fileItem.Path;
                    bool isFolder = fileItem.IsFolder;
                    bool isCloud = fileItem.IsCloudFile;
                    var capturedFileItem = fileItem;

                    if (isIconLayout)
                    {
                        // ===== 图标布局（大/小图标）=====
                        bool isLarge = item.FileAreaLayout == "LargeIcons";
                        double iconSize = isLarge ? 48 : 28;

                        // 项宽不写死：撑满单元格（容器宽度 ÷ 列数），名称在单元格内换行并居中
                        var iconStack = new StackPanel
                        {
                            Margin = new Thickness(4),
                            Cursor = Cursors.Hand,
                            Tag = isFolder ? "__folder__" : null
                        };

                        // 图标（云文件/云目录带云标记；云项保留 Grid 引用供上传进度环叠加）
                        Grid? cloudIconGrid = isCloud ? BuildCloudIcon(isFolder, iconSize) : null;
                        FrameworkElement iconElement = cloudIconGrid != null
                            ? cloudIconGrid
                            : new Emoji.Wpf.TextBlock
                            {
                                Text = isFolder ? "📁" : "📄",
                                FontSize = iconSize,
                                HorizontalAlignment = HorizontalAlignment.Center
                            };
                        // 图标套一层图标大小的 Grid：编辑模式的删除按钮才能贴着图标右缘（而非整个单元格）
                        var iconHolder = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
                        iconHolder.Children.Add(iconElement);
                        iconStack.Children.Add(iconHolder);

                        // 名称
                        var nameText = new Emoji.Wpf.TextBlock
                        {
                            Text = FileItemDisplayName(fileItem),
                            FontSize = isLarge ? 12 : 11,
                            TextAlignment = TextAlignment.Center,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            TextWrapping = TextWrapping.Wrap,
                            MaxHeight = isLarge ? 32 : 16,
                            Foreground = (Brush)FindResource("BrushTextMain"),
                            ToolTip = isCloud ? BuildCloudToolTip(fileItem) : fileItem.Path,
                            HorizontalAlignment = HorizontalAlignment.Center
                        };
                        iconStack.Children.Add(nameText);

                        // 点击打开
                        iconStack.MouseLeftButtonUp += (s, e) =>
                        {
                            if (isCloud) { OpenCloudFile(capturedFileItem); return; }
                            try
                            {
                                if (isFolder)
                                    Process.Start(new ProcessStartInfo("explorer.exe", filePath) { UseShellExecute = false });
                                else
                                    Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
                            }
                            catch { }
                        };

                        // 右键菜单：云文件用云菜单；本地文件用自有菜单（系统右键收进菜单末项）
                        iconStack.MouseRightButtonDown += (s, e) =>
                        {
                            var menu = isCloud
                                ? BuildCloudFileContextMenu(capturedFileItem, item)
                                : BuildFileItemContextMenu(capturedFileItem, item, filePath, isFolder);
                            menu.PlacementTarget = iconStack;
                            menu.IsOpen = true;
                            e.Handled = true;
                        };

                        // 编辑模式：hover 显示删除
                        if (_isEditMode)
                        {
                            var delIconBtn = new Button
                            {
                                Content = "✕", FontSize = 9,
                                Width = 16, Height = 16,
                                Background = Brushes.IndianRed,
                                Foreground = Brushes.White,
                                BorderThickness = new Thickness(0),
                                Padding = new Thickness(0),
                                Cursor = Cursors.Hand,
                                HorizontalAlignment = HorizontalAlignment.Right,
                                Visibility = Visibility.Collapsed,
                                Margin = new Thickness(0, -iconSize - 4, 0, 0)
                            };
                            var delIconBorder = new Border
                            {
                                CornerRadius = Services.ThemeTokens.Radius(8),
                                Child = delIconBtn
                            };
                            delIconBtn.Click += (s, e) =>
                            {
                                item.FileItems.Remove(capturedFileItem);
                                _configManager?.Save();
                                RenderPanels();
                            };
                            iconStack.MouseEnter += (s, e) => delIconBorder.Visibility = Visibility.Visible;
                            iconStack.MouseLeave += (s, e) => delIconBorder.Visibility = Visibility.Collapsed;

                            // 删除按钮叠在 iconHolder 上，随图标居中，不受单元格宽度影响
                            iconHolder.Children.Add(delIconBorder);
                        }
                        listContainer.Children.Add(iconStack);

                        // 目录项支持拖拽接收
                        if (isFolder)
                        {
                            iconStack.AllowDrop = true;
                            // 关键修复：StackPanel 默认 Background=null，空白区不接收命中测试，拖拽会穿透到外层
                            // 被当成“添加到文件区”。设为 Transparent 让整个文件夹项都能接收拖放 → 正确复制进目录。
                            iconStack.Background = Brushes.Transparent;
                            iconStack.DragEnter += (s, e) =>
                            {
                                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                                {
                                    e.Effects = DragDropEffects.Copy;
                                    iconStack.Opacity = 0.6;
                                }
                                e.Handled = true;
                            };
                            iconStack.DragOver += (s, e) =>
                            {
                                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                                {
                                    e.Effects = DragDropEffects.Copy;
                                }
                                e.Handled = true;
                            };
                            iconStack.DragLeave += (s, e) => iconStack.Opacity = 1.0;
                            iconStack.Drop += (s, e) =>
                            {
                                iconStack.Opacity = 1.0;
                                HandleDropOnFolder(s, e, capturedFileItem, item, cloudIconGrid);
                            };
                        }
                    }
                    else
                    {
                        // ===== 列表布局（支持多列）=====
                        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2), Tag = isFolder ? "__folder__" : null };

                        // 删除按钮
                        var delBtn = new Button
                        {
                            Content = "✕", FontSize = FS(10),
                            Padding = new Thickness(3, 0, 3, 0),
                            Background = Brushes.Transparent,
                            Foreground = (Brush)FindResource("BrushTextMuted"),
                            BorderThickness = new Thickness(0),
                            Cursor = Cursors.Hand,
                            Visibility = Visibility.Collapsed
                        };
                        delBtn.Click += (s, e) =>
                        {
                            item.FileItems.Remove(capturedFileItem);
                            _configManager?.Save();
                            RenderPanels();
                        };

                        // 打开按钮
                        var openBtn = new Button
                        {
                            Content = "📂", FontSize = FS(10),
                            Padding = new Thickness(3, 0, 3, 0),
                            Background = Brushes.Transparent,
                            BorderThickness = new Thickness(0),
                            Cursor = Cursors.Hand,
                            Visibility = Visibility.Collapsed
                        };
                        openBtn.Click += (s, e) =>
                        {
                            if (isCloud) { OpenCloudFile(capturedFileItem); return; }
                            try { Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true }); }
                            catch { }
                        };

                        // 图标 + 名称（云文件/云目录带云标记）
                        var nameBlock = new Emoji.Wpf.TextBlock
                        {
                            Text = FileItemDisplayName(fileItem),
                            VerticalAlignment = VerticalAlignment.Center,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            Foreground = (Brush)FindResource("BrushTextMain"),
                            ToolTip = isCloud ? BuildCloudToolTip(fileItem) : fileItem.Path
                        };
                        var iconNamePanel = new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            VerticalAlignment = VerticalAlignment.Center,
                            Cursor = Cursors.Hand
                        };
                        Grid? cloudIconGrid = isCloud ? BuildCloudIcon(isFolder, 15) : null;
                        FrameworkElement iconEl = cloudIconGrid != null
                            ? cloudIconGrid
                            : new Emoji.Wpf.TextBlock
                            {
                                Text = isFolder ? "📁" : "📄",
                                FontSize = FS(15),
                                VerticalAlignment = VerticalAlignment.Center,
                                Margin = new Thickness(0, 0, 5, 0)
                            };
                        iconNamePanel.Children.Add(iconEl);
                        iconNamePanel.Children.Add(nameBlock);

                        iconNamePanel.MouseLeftButtonUp += (s, e) =>
                        {
                            if (isCloud) { OpenCloudFile(capturedFileItem); return; }
                            try
                            {
                                if (isFolder)
                                    Process.Start(new ProcessStartInfo("explorer.exe", filePath) { UseShellExecute = false });
                                else
                                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = false });
                            }
                            catch { }
                        };

                        DockPanel.SetDock(delBtn, Dock.Right);
                        DockPanel.SetDock(openBtn, Dock.Right);
                        row.Children.Add(delBtn);
                        row.Children.Add(openBtn);
                        row.Children.Add(iconNamePanel);

                        // 右键菜单：云文件用云菜单；本地文件用自有菜单（系统右键收进菜单末项）
                        row.MouseRightButtonDown += (s, e) =>
                        {
                            var menu = isCloud
                                ? BuildCloudFileContextMenu(capturedFileItem, item)
                                : BuildFileItemContextMenu(capturedFileItem, item, filePath, isFolder);
                            menu.PlacementTarget = row;
                            menu.IsOpen = true;
                            e.Handled = true;
                        };

                        // hover 显示按钮
                        if (_isEditMode)
                        {
                            row.MouseEnter += (s, e) => { delBtn.Visibility = Visibility.Visible; openBtn.Visibility = Visibility.Visible; };
                            row.MouseLeave += (s, e) => { delBtn.Visibility = Visibility.Collapsed; openBtn.Visibility = Visibility.Collapsed; };
                        }
                        else
                        {
                            row.MouseEnter += (s, e) => { openBtn.Visibility = Visibility.Visible; };
                            row.MouseLeave += (s, e) => { openBtn.Visibility = Visibility.Collapsed; };
                        }

                        // 目录项支持拖拽接收
                        if (isFolder)
                        {
                            row.AllowDrop = true;
                            // 关键修复：DockPanel 默认 Background=null，空白区拖拽穿透（同图标布局）→ 设 Transparent
                            row.Background = Brushes.Transparent;
                            row.DragEnter += (s, e) =>
                            {
                                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                                {
                                    e.Effects = DragDropEffects.Copy;
                                    row.Background = (Brush)FindResource("BrushListViewItemMouseOver");
                                }
                                e.Handled = true;
                            };
                            row.DragOver += (s, e) =>
                            {
                                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                                {
                                    e.Effects = DragDropEffects.Copy;
                                }
                                e.Handled = true;
                            };
                            row.DragLeave += (s, e) => row.Background = Brushes.Transparent;
                            row.Drop += (s, e) =>
                            {
                                row.Background = Brushes.Transparent;
                                HandleDropOnFolder(s, e, capturedFileItem, item, cloudIconGrid);
                            };
                        }

                        listContainer.Children.Add(row);
                    }
                }
                container.Children.Add(listBorder);
            }

            // 基于 ModuleControl 基础组件包装
            var module = CreateModuleControl(Framework.Lang.T("nativePanel.fileArea"), item);

            var addFileMi = new MenuItem { Header = Framework.Lang.T("nativePanel.addFileEmoji") };
            addFileMi.Click += (s, e) => AddFileToArea(item);
            module.AddCustomMenuItem(addFileMi);

            var addFolderMi = new MenuItem { Header = Framework.Lang.T("nativePanel.addFolderEmoji") };
            addFolderMi.Click += (s, e) => AddFolderToArea(item);
            module.AddCustomMenuItem(addFolderMi);

            var addCloudFileMi = new MenuItem { Header = Framework.Lang.T("cloudDrive.addCloudFileEmoji") };
            addCloudFileMi.Click += (s, e) => AddCloudFileToArea(item);
            module.AddCustomMenuItem(addCloudFileMi);

            // 布局子菜单
            var layoutMenu = new MenuItem { Header = Framework.Lang.T("common.layout") };
            var largeIconsMi = new MenuItem { Header = Framework.Lang.T("nativePanel.largeIcons"), IsCheckable = true, IsChecked = item.FileAreaLayout == "LargeIcons" };
            largeIconsMi.Click += (s, e) => { item.FileAreaLayout = "LargeIcons"; _configManager?.Save(); RenderPanels(); };
            layoutMenu.Items.Add(largeIconsMi);
            var smallIconsMi = new MenuItem { Header = Framework.Lang.T("nativePanel.smallIcons"), IsCheckable = true, IsChecked = item.FileAreaLayout == "SmallIcons" };
            smallIconsMi.Click += (s, e) => { item.FileAreaLayout = "SmallIcons"; _configManager?.Save(); RenderPanels(); };
            layoutMenu.Items.Add(smallIconsMi);
            var listMi = new MenuItem { Header = Framework.Lang.T("common.list"), IsCheckable = true, IsChecked = item.FileAreaLayout == "List" };
            listMi.Click += (s, e) => { item.FileAreaLayout = "List"; _configManager?.Save(); RenderPanels(); };
            layoutMenu.Items.Add(listMi);
            var popupMi = new MenuItem { Header = Framework.Lang.T("nativePanel.popup"), IsCheckable = true, IsChecked = item.FileAreaLayout == "Popup" };
            popupMi.Click += (s, e) => { item.FileAreaLayout = "Popup"; _configManager?.Save(); RenderPanels(); };
            layoutMenu.Items.Add(popupMi);
            module.AddCustomMenuItem(layoutMenu);

            // 列数子菜单
            var columnsMenu = new MenuItem { Header = Framework.Lang.T("common.columns") };
            for (int col = 1; col <= 4; col++)
            {
                var colItem = new MenuItem { Header = Framework.Lang.TF("nativePanel.columnCountValue", col), IsCheckable = true, IsChecked = item.FileAreaColumns == col };
                int colCount = col;
                colItem.Click += (s, e) => { item.FileAreaColumns = colCount; _configManager?.Save(); RenderPanels(); };
                columnsMenu.Items.Add(colItem);
            }
            module.AddCustomMenuItem(columnsMenu);

            module.SetContent(container);
            return module;
        }

        private void AddFileToArea(PanelItem item)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Multiselect = true,
                Title = Framework.Lang.T("cloudDrive.selectFiles")
            };
            if (dialog.ShowDialog() == true)
            {
                item.FileItems ??= new List<FileAreaItem>();
                foreach (var path in dialog.FileNames)
                {
                    item.FileItems.Add(new FileAreaItem
                    {
                        Path = path,
                        Name = System.IO.Path.GetFileName(path),
                        IsFolder = false
                    });
                }
                _configManager?.Save();
                RenderPanels();
            }
        }

        private void AddFolderToArea(PanelItem item)
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = Framework.Lang.T("nativePanel.selectFolder"),
                Multiselect = false
            };
            if (dialog.ShowDialog() == true)
            {
                item.FileItems ??= new List<FileAreaItem>();
                item.FileItems.Add(new FileAreaItem
                {
                    Path = dialog.FolderName,
                    Name = System.IO.Path.GetFileName(dialog.FolderName),
                    IsFolder = true
                });
                _configManager?.Save();
                RenderPanels();
            }
        }

        /// <summary>弹出云文件导入对话框，选择云盘或输入云文件ID导入</summary>
        private void AddCloudFileToArea(PanelItem item)
        {
            var dialog = new AddCloudFileDialog { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() == true && dialog.Results is { Count: > 0 })
            {
                item.FileItems ??= new List<FileAreaItem>();
                item.FileItems.AddRange(dialog.Results);
                _configManager?.Save();
                RenderPanels();
            }
        }

        /// <summary>云文件 ToolTip：云盘名 + 文件ID/链接</summary>
        private static string BuildCloudToolTip(FileAreaItem fileItem)
        {
            string space = string.IsNullOrEmpty(fileItem.CloudSpaceName) ? Framework.Lang.T("cloudDrive.networkFile") : fileItem.CloudSpaceName;
            string target = fileItem.CloudFileId ?? fileItem.CloudUrl ?? fileItem.Path;
            return $"☁️ {space}：{target}";
        }

        /// <summary>打开云文件：云目录直接用云盘查看器打开并定位；链接用浏览器打开；纯ID（非网址）复制到剪贴板</summary>
        private void OpenCloudFile(FileAreaItem fileItem)
        {
            // 百度网盘：用百度网盘窗口打开
            if (fileItem.CloudSpaceName == "百度网盘")
            {
                if (fileItem.IsFolder && !string.IsNullOrEmpty(fileItem.CloudFileId))
                    new BaiduPanWindow(fileItem.CloudFileId, fileItem.Name).Show();
                else
                    new BaiduPanWindow().Show();
                return;
            }

            // 外部存储源（S3/WebDAV）：文件夹定位到云盘窗口打开，文件走认证下载后打开（无需元桌登录）
            var externalBackend = DriveBackends.ResolveBySpaceId(fileItem.CloudSpaceId);
            if (externalBackend != null)
            {
                if (fileItem.IsFolder || string.IsNullOrEmpty(fileItem.CloudFileId))
                {
                    if (externalBackend is S3DriveBackend s3Backend)
                        new CloudDriveWindow(s3Backend.Source, fileItem.CloudFileId, fileItem.Name).Show();
                    else if (externalBackend is WebDavDriveBackend davBackend)
                        new CloudDriveWindow(davBackend.Source, fileItem.CloudFileId, fileItem.Name).Show();
                    return;
                }
                _ = DownloadAndOpenExternalFileAsync(externalBackend, fileItem);
                return;
            }

            // 云目录：直接打开云盘查看器并定位到该目录
            if (fileItem.IsFolder && !string.IsNullOrEmpty(fileItem.CloudFileId))
            {
                new CloudDriveWindow(fileItem.CloudFileId, fileItem.Name).Show();
                return;
            }

            // 元桌云盘文件（内置空间 + 有文件记录 ID）：向后端请求预签名直链，下载到临时目录后用默认程序打开
            var metadeskSpace = string.IsNullOrEmpty(fileItem.CloudSpaceId)
                ? null
                : CloudSpaceManager.GetAll().Find(sp => sp.Id == fileItem.CloudSpaceId);
            if (metadeskSpace != null && metadeskSpace.IsBuiltin && !string.IsNullOrEmpty(fileItem.CloudFileId))
            {
                _ = DownloadAndOpenCloudFileAsync(
                    savePath => CloudDriveService.Instance.DownloadViaPresignedUrlAsync(fileItem.CloudFileId!, savePath, null),
                    fileItem);
                return;
            }

            // 其余（云空间主页 / 网络文件）：是网址用浏览器打开，纯 ID 复制到剪贴板
            try
            {
                string url = fileItem.CloudUrl ?? "";
                if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                 || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                }
                else if (!string.IsNullOrEmpty(fileItem.CloudFileId))
                {
                    // 纯ID（非链接）：复制到剪贴板，方便粘贴到对应云盘客户端
                    Clipboard.SetText(fileItem.CloudFileId);
                }
            }
            catch { }
        }

        /// <summary>外部存储源（S3/WebDAV）文件：认证下载到临时目录后打开（已有临时文件则复用）</summary>
        private System.Threading.Tasks.Task DownloadAndOpenExternalFileAsync(IDriveBackend backend, FileAreaItem fileItem)
            => DownloadAndOpenCloudFileAsync(
                (savePath) => backend.DownloadToFileAsync(new CloudDriveFile { Id = fileItem.CloudFileId ?? "", Name = fileItem.Name }, savePath, null),
                fileItem);

        /// <summary>云文件统一临时缓存打开：下载到 %TEMP%\SideDesk\cloud-open（已存在则复用）后用默认程序打开</summary>
        private async System.Threading.Tasks.Task DownloadAndOpenCloudFileAsync(Func<string, System.Threading.Tasks.Task<bool>> download, FileAreaItem fileItem)
        {
            try
            {
                string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SideDesk", "cloud-open");
                System.IO.Directory.CreateDirectory(dir);
                string safeName = string.Join("_", (fileItem.Name ?? "file").Split(System.IO.Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
                if (string.IsNullOrWhiteSpace(safeName)) safeName = "file";
                string idPart = (fileItem.Id ?? "").Replace("-", "");
                if (idPart.Length == 0) idPart = "cloud";
                string savePath = System.IO.Path.Combine(dir, $"{idPart[..Math.Min(8, idPart.Length)]}_{safeName}");

                if (!System.IO.File.Exists(savePath))
                {
                    bool ok = await download(savePath);
                    if (!ok)
                    {
                        MessageBox.Show(Framework.Lang.T("cloudDrive.downloadFailedPleaseTry"), Framework.Lang.T("common.operationFailed"), MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                }
                Process.Start(new ProcessStartInfo(savePath) { UseShellExecute = true });
            }
            catch
            {
                MessageBox.Show(Framework.Lang.T("cloudDrive.downloadFailedPleaseTry"), Framework.Lang.T("common.operationFailed"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>文件区项显示名：别名优先，未设别名回退原始文件名</summary>
        private static string FileItemDisplayName(FileAreaItem f) =>
            string.IsNullOrWhiteSpace(f.Alias) ? f.Name : f.Alias!;

        /// <summary>向菜单加入「编辑别名」项：别名屏幕上优先显示，清空恢复原名</summary>
        private void AddEditAliasMenuItem(ContextMenu ctx, FileAreaItem fileItem)
        {
            var aliasMi = new MenuItem { Header = Framework.Lang.T("nativePanel.editAlias") };
            aliasMi.Click += (s, e) =>
            {
                var dlg = new EditAliasDialog(fileItem.Name, fileItem.Path, fileItem.Alias) { Owner = Window.GetWindow(this) };
                if (dlg.ShowDialog() != true) return;
                // 留空 = 清除别名恢复显示原名；填得与原名相同也视为无别名，不存冗余值
                var alias = dlg.Alias;
                fileItem.Alias = (string.IsNullOrEmpty(alias) || alias == fileItem.Name) ? null : alias;
                _configManager?.Save();
                RenderPanels();
            };
            ctx.Items.Add(aliasMi);
        }

        /// <summary>
        /// 本地文件/文件夹项右键菜单：编辑别名 / 打开 / 打开所在位置 / 移除 / 系统右键菜单。
        /// 原「项上右键直接弹资源管理器原生菜单」改由末项「系统右键菜单」承载，
        /// 让别名等自有操作成为右键第一入口。
        /// </summary>
        private ContextMenu BuildFileItemContextMenu(FileAreaItem fileItem, PanelItem panelItem, string filePath, bool isFolder)
        {
            var ctx = new ContextMenu();
            AddEditAliasMenuItem(ctx, fileItem);

            var openMi = new MenuItem { Header = Framework.Lang.T("common.open") };
            openMi.Click += (s, e) =>
            {
                try
                {
                    if (isFolder)
                        Process.Start(new ProcessStartInfo("explorer.exe", filePath) { UseShellExecute = false });
                    else
                        Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
                }
                catch { }
            };
            ctx.Items.Add(openMi);

            var locMi = new MenuItem { Header = Framework.Lang.T("nativePanel.openLocation") };
            locMi.Click += (s, e) =>
            {
                try
                {
                    if (isFolder)
                        Process.Start(new ProcessStartInfo("explorer.exe", filePath) { UseShellExecute = false });
                    else
                        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = false });
                }
                catch { }
            };
            ctx.Items.Add(locMi);

            var removeMi = new MenuItem { Header = Framework.Lang.T("nativePanel.removeFromArea") };
            removeMi.Click += (s, e) =>
            {
                panelItem.FileItems?.Remove(fileItem);
                _configManager?.Save();
                RenderPanels();
            };
            ctx.Items.Add(removeMi);

            ctx.Items.Add(new Separator());

            // 原系统右键功能收进菜单项：弹资源管理器原生上下文菜单（复制/重命名/属性等）
            var sysMi = new MenuItem { Header = Framework.Lang.T("nativePanel.systemContextMenu") };
            sysMi.Click += (s, e) =>
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(Window.GetWindow(this)).Handle;
                var pt = System.Windows.Forms.Cursor.Position;
                NativeMethods.ShowExplorerContextMenu(hwnd, filePath, pt.X, pt.Y);
            };
            ctx.Items.Add(sysMi);

            return ctx;
        }

        /// <summary>云文件右键菜单：打开 / 复制链接 / 复制文件ID / 删除</summary>
        private ContextMenu BuildCloudFileContextMenu(FileAreaItem fileItem, PanelItem panelItem)
        {
            var ctx = new ContextMenu();

            // 别名对云文件同样有效：屏幕上优先显示别名
            AddEditAliasMenuItem(ctx, fileItem);
            ctx.Items.Add(new Separator());

            var openMi = new MenuItem { Header = Framework.Lang.T("common.open") };
            openMi.Click += (s, e) => OpenCloudFile(fileItem);
            ctx.Items.Add(openMi);

            var copyLinkMi = new MenuItem { Header = Framework.Lang.T("nativePanel.copyLink") };
            copyLinkMi.Click += (s, e) =>
            {
                try { Clipboard.SetText(fileItem.CloudUrl ?? fileItem.Path); } catch { }
            };
            ctx.Items.Add(copyLinkMi);

            if (!string.IsNullOrEmpty(fileItem.CloudFileId))
            {
                var copyIdMi = new MenuItem { Header = Framework.Lang.T("nativePanel.copyFileId") };
                copyIdMi.Click += (s, e) =>
                {
                    try { Clipboard.SetText(fileItem.CloudFileId); } catch { }
                };
                ctx.Items.Add(copyIdMi);
            }

            ctx.Items.Add(new Separator());

            var delMi = new MenuItem { Header = Framework.Lang.T("common.delete") };
            delMi.Click += (s, e) =>
            {
                panelItem.FileItems?.Remove(fileItem);
                _configManager?.Save();
                RenderPanels();
            };
            ctx.Items.Add(delMi);

            return ctx;
        }

        /// <summary>打开文件或文件夹</summary>
        private void OpenFileOrFolder(string path, bool isFolder)
        {
            try
            {
                if (isFolder)
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = false });
                }
                else
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });
                }
            }
            catch { }
        }

        /// <summary>云操作登录态校验：未登录时提示用户并返回 false</summary>
        private bool EnsureLoggedInForCloud()
        {
            var app = (App)Application.Current;
            if (!string.IsNullOrEmpty(app.AppSettings.AccountToken)) return true;
            ThemedMessageBox.Show(Window.GetWindow(this), Framework.Lang.T("common.loginRequiredToContinue"), Framework.Lang.T("common.notice"));
            return false;
        }

        /// <summary>处理文件拖拽到文件夹（本地目录执行复制；云目录则上传到对应云盘目录）</summary>
        private void HandleDropOnFolder(object sender, DragEventArgs e, FileAreaItem folderItem, PanelItem panelItem, Grid? cloudIconGrid = null)
        {
            // 云目录：上传到对应云盘目录（外部存储源直连无需登录；内置元桌云盘需登录）
            if (folderItem.IsCloudFile)
            {
                var folderBackend = DriveBackends.ResolveBySpaceId(folderItem.CloudSpaceId);
                if (folderBackend == null && !EnsureLoggedInForCloud())
                {
                    e.Handled = true; // 截止冒泡，避免落到外层被当成“添加到文件区”
                    return;
                }
                HandleDropOnCloudFolder(e, folderItem, cloudIconGrid, folderBackend);
                return;
            }

            string folderPath = folderItem.Path;
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                int okCount = 0;
                foreach (var path in files)
                {
                    var fileName = System.IO.Path.GetFileName(path);
                    var destPath = System.IO.Path.Combine(folderPath, fileName);

                    try
                    {
                        if (System.IO.File.Exists(path))
                        {
                            // 复制文件到目标目录
                            System.IO.File.Copy(path, destPath, overwrite: true);
                            okCount++;
                        }
                        else if (System.IO.Directory.Exists(path))
                        {
                            // 复制目录到目标目录
                            CopyDirectory(path, destPath);
                            okCount++;
                        }
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(Framework.Lang.TF("nativePanel.copyFailed", ex.Message));
                    }
                }
                // 文件已复制进目标目录，不再在文件区顶层重复列出（符合“放入文件夹”语义）。
                // 轻量成功反馈：短暂高亮该文件夹项。
                if (okCount > 0 && sender is DependencyObject dobj && TryFindResource("BrushListViewItemMouseOver") is Brush hl)
                {
                    // sender 是文件夹项容器：图标/列表布局为 Panel(StackPanel/DockPanel)，弹出布局为 Border，统一用 DependencyProperty 设 Background
                    DependencyProperty? bgProp = sender switch
                    {
                        Panel => Panel.BackgroundProperty,
                        Border => Border.BackgroundProperty,
                        Control => Control.BackgroundProperty,
                        _ => null
                    };
                    if (bgProp != null)
                    {
                        dobj.SetValue(bgProp, hl);
                        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                        timer.Tick += (_, _) => { dobj.SetValue(bgProp, Brushes.Transparent); timer.Stop(); };
                        timer.Start();
                    }
                }
                e.Handled = true;
            }
        }

        /// <summary>将拖入的文件/目录添加到文件区列表（返回是否已处理）</summary>
        private bool AddDroppedFilesToArea(DragEventArgs e, PanelItem item)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return false;
            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            item.FileItems ??= new List<FileAreaItem>();
            foreach (var path in files)
            {
                var isDir = System.IO.Directory.Exists(path);
                item.FileItems.Add(new FileAreaItem
                {
                    Path = path,
                    Name = System.IO.Path.GetFileName(path),
                    IsFolder = isDir
                });
            }
            _configManager?.Save();
            RenderPanels();
            e.Handled = true;
            return true;
        }

        /// <summary>构建云文件/云目录图标：基础图标 + 右下角云标记</summary>
        private static Grid BuildCloudIcon(bool isFolder, double iconSize)
        {
            var grid = new Grid
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            grid.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = isFolder ? "📁" : "📄",
                FontSize = iconSize,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            grid.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = "☁️",
                FontSize = Math.Max(8, iconSize * 0.45),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom
            });
            return grid;
        }

        /// <summary>弹出显示布局：文件夹图标+label 触发按钮，点击弹出浮层列出所有文件项（参考快捷组弹出菜单效果）</summary>
        private UIElement BuildFileAreaPopupContent(PanelItem item)
        {
            // label：取卡片标题（去掉开头 emoji 避免与文件夹图标重复）并附加项数
            string title = string.IsNullOrEmpty(item.Title) ? Framework.Lang.T("common.fileArea") : item.Title;
            string label = StripLeadingEmoji(title);
            if (label.Length == 0) label = Framework.Lang.T("common.fileArea");
            label = $"{label}（{item.FileItems?.Count ?? 0}）";

            // 竖排：上方大图标 + 下方 label（桌面快捷方式风格）
            var triggerContent = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center };
            triggerContent.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = "📁",
                FontSize = FS(30),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            triggerContent.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = label,
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 3, 0, 0),
                MaxWidth = 120,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = (Brush)FindResource("BrushTextMain")
            });

            var triggerBtn = new Button
            {
                Content = triggerContent,
                Style = (Style)FindResource("GhostButtonStyle"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(2),
                Padding = new Thickness(10, 4, 10, 4)
            };

            var itemPopup = new Popup
            {
                PlacementTarget = triggerBtn,
                Placement = PlacementMode.Bottom,
                StaysOpen = false,
                AllowsTransparency = true
            };

            var popupStack = new StackPanel { Orientation = Orientation.Vertical };
            var fileItems = item.FileItems;   // 未初始化（null）等同于没有文件项
            if (fileItems is not { Count: > 0 })
            {
                // 空状态提示：点击直接打开添加文件对话框（并关闭弹窗）
                popupStack.Children.Add(BuildEmptyAddTip(Framework.Lang.T("nativePanel.noFilesClickTo"),
                    () => { itemPopup.IsOpen = false; AddFileToArea(item); },
                    new Thickness(10, 8, 10, 8)));
            }
            else
            {
                foreach (var fileItem in fileItems.OrderByDescending(f => f.AddedAt))
                    popupStack.Children.Add(BuildFileAreaPopupItem(fileItem, item, itemPopup));
            }

            var popupScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MaxHeight = 360,
                Content = popupStack
            };

            var popupBorder = new Border
            {
                Background = (Brush)FindResource("BrushBG"),
                BorderBrush = (Brush)FindResource("BrushBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = Services.ThemeTokens.Radius(6),
                Padding = new Thickness(4),
                MinWidth = 190,
                Child = popupScroll
            };
            itemPopup.Child = popupBorder;

            triggerBtn.Click += (s, e) => { itemPopup.IsOpen = !itemPopup.IsOpen; };

            // 拖拽支持：拖文件悬停到触发图标时自动浮动出列表，便于继续拖入列表内的目录；
            // 直接释放在触发图标上 = 添加到本文件区
            triggerBtn.AllowDrop = true;
            triggerBtn.DragEnter += (s, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    itemPopup.IsOpen = true; // 浮动出列表供选择目标目录
                    e.Effects = DragDropEffects.Copy;
                }
                e.Handled = true;
            };
            triggerBtn.DragOver += (s, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            };
            triggerBtn.Drop += (s, e) =>
            {
                itemPopup.IsOpen = false;
                AddDroppedFilesToArea(e, item); // 拖到主弹出文件夹 = 添加到本文件区
            };

            // 浮层空白处也可接收拖放：释放 = 添加到本文件区（目录行自己处理并截止冒泡）
            popupBorder.AllowDrop = true;
            popupBorder.DragOver += (s, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            };
            popupBorder.Drop += (s, e) =>
            {
                itemPopup.IsOpen = false;
                AddDroppedFilesToArea(e, item);
            };

            return triggerBtn;
        }

        /// <summary>弹出显示布局浮层内的文件项：图标+名称，点击打开，云文件支持右键菜单</summary>
        private UIElement BuildFileAreaPopupItem(FileAreaItem fileItem, PanelItem panelItem, Popup popup)
        {
            bool isFolder = fileItem.IsFolder;
            bool isCloud = fileItem.IsCloudFile;
            string filePath = fileItem.Path;

            var row = new Border
            {
                Padding = new Thickness(8, 5, 8, 5),
                CornerRadius = Services.ThemeTokens.Radius(4),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand
            };
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            Grid? cloudIconGrid = isCloud ? BuildCloudIcon(isFolder, 15) : null;
            FrameworkElement iconEl = cloudIconGrid != null
                ? cloudIconGrid
                : new Emoji.Wpf.TextBlock
                {
                    Text = isFolder ? "📁" : "📄",
                    FontSize = FS(15),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 7, 0)
                };
            sp.Children.Add(iconEl);
            sp.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = fileItem.Name,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = (Brush)FindResource("BrushTextMain"),
                ToolTip = isCloud ? BuildCloudToolTip(fileItem) : fileItem.Path
            });
            row.Child = sp;

            var hoverBrush = (Brush)FindResource("BrushListViewItemMouseOver");
            row.MouseEnter += (s, e) => row.Background = hoverBrush;
            row.MouseLeave += (s, e) => row.Background = Brushes.Transparent;

            // 拖拽接收：目录行→复制到该目录（云目录走上传）；文件行→添加到本文件区
            row.AllowDrop = true;
            row.DragEnter += (s, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    e.Effects = DragDropEffects.Copy;
                    row.Background = hoverBrush;
                }
                e.Handled = true;
            };
            row.DragOver += (s, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            };
            row.DragLeave += (s, e) => row.Background = Brushes.Transparent;
            row.Drop += (s, e) =>
            {
                row.Background = Brushes.Transparent;
                if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                popup.IsOpen = false;
                if (isFolder)
                {
                    // 目录行：把文件复制进该目录（云目录走上传流程）
                    HandleDropOnFolder(s, e, fileItem, panelItem, cloudIconGrid);
                }
                else
                {
                    // 文件行：拖到内置云盘文件需要登录；外部存储源直连免登录；本地文件则把拖入的文件添加到本文件区
                    if (fileItem.IsCloudFile && DriveBackends.ResolveBySpaceId(fileItem.CloudSpaceId) == null && !EnsureLoggedInForCloud()) return;
                    AddDroppedFilesToArea(e, panelItem);
                }
            };

            // 点击打开（并关闭浮层）：文件夹用资源管理器打开，文件直接打开，云文件走云逻辑
            row.MouseLeftButtonUp += (s, e) =>
            {
                popup.IsOpen = false;
                if (isCloud) { OpenCloudFile(fileItem); return; }
                try
                {
                    if (isFolder)
                        Process.Start(new ProcessStartInfo("explorer.exe", filePath) { UseShellExecute = false });
                    else
                        Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
                }
                catch { }
            };

            // 云文件右键菜单
            row.MouseRightButtonDown += (s, e) =>
            {
                if (isCloud)
                {
                    var cloudMenu = BuildCloudFileContextMenu(fileItem, panelItem);
                    cloudMenu.PlacementTarget = row;
                    cloudMenu.IsOpen = true;
                    e.Handled = true;
                }
            };

            return row;
        }

        /// <summary>去掉标题开头的 emoji/符号（如“📁 文件区”→“文件区”）</summary>
        private static string StripLeadingEmoji(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            int i = 0;
            while (i < s.Length)
            {
                char c = s[i];
                if (char.IsSurrogate(c)) { i += 2; continue; }                    // emoji 代理对
                if (c == '\uFE0F' || char.IsWhiteSpace(c)) { i++; continue; }     // 变体选择符/空白
                var cat = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(s, i);
                if (cat == System.Globalization.UnicodeCategory.OtherSymbol) { i++; continue; }
                break;
            }
            return s.Substring(i).Trim();
        }

        /// <summary>拖拽文件到云目录：上传到对应云盘目录，并在目录图标上显示环形进度条（backend 非空时上传到外部存储源）</summary>
        private async void HandleDropOnCloudFolder(DragEventArgs e, FileAreaItem folderItem, Grid? iconGrid, IDriveBackend? backend = null)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Handled = true;

            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            var localFiles = files.Where(System.IO.File.Exists).ToList();
            if (localFiles.Count == 0) return;
            string parentId = folderItem.CloudFileId ?? "";
            if (string.IsNullOrEmpty(parentId))
            {
                if (backend == null) return;
                parentId = backend.RootId;
            }

            // 上传前预检：元桌云盘查登录态，外部存储源（S3/WebDAV）试探目录连通性/凭证，
            // 拦截“注定失败”的上传（未登录/连不上/凭证无效），避免进度环走完才静默失败。
            string? probeError = backend != null
                ? await backend.ProbeWritableAsync(parentId)
                : await CloudDriveService.Instance.ProbeUploadAsync();
            if (probeError != null)
            {
                MessageBox.Show(probeError, Framework.Lang.T("cloudDrive.uploadResult"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // 在云目录图标上挂载环形进度条
            RingProgress? ring = null;
            if (iconGrid != null)
            {
                double size = iconGrid.ActualWidth > 0 ? Math.Max(iconGrid.ActualWidth, iconGrid.ActualHeight) : 32;
                ring = new RingProgress(size);
                iconGrid.Children.Add(ring.Root);
            }

            int total = localFiles.Count;
            int done = 0;
            var failedNames = new List<string>();
            string? lastError = null;
            foreach (var path in localFiles)
            {
                var ringRef = ring;
                int doneRef = done;
                Action<double> onProgress = pct =>
                {
                    double frac = (doneRef + pct / 100.0) / total;
                    Dispatcher.BeginInvoke(new Action(() => ringRef?.SetProgress(frac)));
                };
                bool success = backend != null
                    ? await backend.UploadFileAsync(path, parentId, onProgress)
                    : await Task.Run(() => CloudDriveService.Instance.UploadFileAsync(path, parentId, onProgress));
                if (success) done++;
                else
                {
                    failedNames.Add(System.IO.Path.GetFileName(path));
                    // 记录首个失败原因（backend.LastUploadError 已在上传失败时本地化）
                    lastError ??= backend?.LastUploadError ?? CloudDriveService.Instance.LastUploadError;
                }
                ring?.SetProgress((double)done / total);
            }

            // 短暂停留后移除进度条（全成功满格；有失败停在真实比例，避免误导为成功）
            if (ring != null && iconGrid != null)
            {
                ring.SetProgress(done == total ? 1 : (double)done / total);
                await Task.Delay(500);
                iconGrid.Children.Remove(ring.Root);
            }

            // 明确失败提示：不再静默——列出失败文件与原因（无写入权限/网络等）
            if (failedNames.Count > 0)
            {
                string names = string.Join("、", failedNames.Take(3)) + (failedNames.Count > 3 ? " …" : "");
                string reason = lastError ?? Framework.Lang.T("cloudDrive.uploadFailedReason");
                string msg = Framework.Lang.TF("cloudDrive.uploadSummary", done, failedNames.Count)
                             + "\n" + names + "\n" + reason;
                MessageBox.Show(msg, Framework.Lang.T("cloudDrive.uploadResult"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>环形进度条：叠加在图标上显示上传进度</summary>
        private sealed class RingProgress
        {
            public Grid Root { get; }
            private readonly Path _arc;
            private readonly double _center;
            private readonly double _radius;

            public RingProgress(double size)
            {
                double thickness = Math.Max(2.5, size * 0.09);
                _center = size / 2;
                _radius = (size - thickness) / 2;

                Root = new Grid
                {
                    Width = size,
                    Height = size,
                    IsHitTestVisible = false,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                // 轨道（整环，半透明灰）
                Root.Children.Add(new Ellipse
                {
                    Stroke = new SolidColorBrush(Color.FromArgb(90, 128, 128, 128)),
                    StrokeThickness = thickness
                });
                // 进度弧（主题色）
                _arc = new Path
                {
                    Stroke = (Application.Current.TryFindResource("BrushAccent") as Brush) ?? Brushes.DodgerBlue,
                    StrokeThickness = thickness,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                };
                Root.Children.Add(_arc);
            }

            /// <summary>设置进度（0~1）</summary>
            public void SetProgress(double fraction)
            {
                _arc.Data = fraction <= 0.001 ? Geometry.Empty : BuildArc(fraction);
            }

            private Geometry BuildArc(double fraction)
            {
                fraction = Math.Clamp(fraction, 0, 0.9999);
                double angle = fraction * 2 * Math.PI;
                double endX = _center + _radius * Math.Sin(angle);
                double endY = _center - _radius * Math.Cos(angle);
                var figure = new PathFigure { StartPoint = new Point(_center, _center - _radius) };
                figure.Segments.Add(new ArcSegment
                {
                    Point = new Point(endX, endY),
                    Size = new Size(_radius, _radius),
                    IsLargeArc = fraction > 0.5,
                    SweepDirection = SweepDirection.Clockwise
                });
                var geo = new PathGeometry();
                geo.Figures.Add(figure);
                return geo;
            }
        }

        /// <summary>递归复制目录</summary>
        private static void CopyDirectory(string sourceDir, string destDir)
        {
            System.IO.Directory.CreateDirectory(destDir);
            foreach (var file in System.IO.Directory.GetFiles(sourceDir))
            {
                System.IO.File.Copy(file, System.IO.Path.Combine(destDir, System.IO.Path.GetFileName(file)), true);
            }
            foreach (var dir in System.IO.Directory.GetDirectories(sourceDir))
            {
                CopyDirectory(dir, System.IO.Path.Combine(destDir, System.IO.Path.GetFileName(dir)));
            }
        }

        #region 剪贴板历史面板

        private UIElement BuildClipboardHistoryWidget(PanelItem item)
        {
            var container = new StackPanel();
            _clipboardHistoryContainer = container;

            // 初始化剪贴板监控服务
            EnsureClipboardServiceStarted();

            // 初始渲染
            RefreshClipboardHistoryUI();

            var module = CreateModuleControl(Framework.Lang.T("nativePanel.clipboardHistory"), item);

            // 标题栏右侧：历史弹窗按钮（点击弹出侧边 popup，列出最近 50 条）
            var expandBtn = new Button
            {
                Content = "⤢",
                FontSize = 12,
                Padding = new Thickness(4, 0, 4, 0),
                Background = Brushes.Transparent,
                Foreground = (Brush)FindResource("BrushTextMuted"),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = Framework.Lang.T("nativePanel.viewRecentClipboardHistory")
            };
            expandBtn.Click += (s, e) => ShowClipboardHistoryPopup(expandBtn);
            DockPanel.SetDock(expandBtn, Dock.Right);
            module.Header.Children.Add(expandBtn);

            module.SetContent(container);
            return module;
        }

        private void EnsureClipboardServiceStarted()
        {
            if (_clipboardService != null) return;

            // 使用全局单例，与 MCP / AI 工具共享同一份剪贴板历史数据
            _clipboardService = ClipboardService.Instance;
            _clipboardService.ClipboardChanged += () =>
            {
                Dispatcher.BeginInvoke((Action)RefreshClipboardHistoryUI,
                    System.Windows.Threading.DispatcherPriority.Background);
            };

            // 传入主窗口句柄，确保剪贴板消息可靠送达
            IntPtr mainHwnd = IntPtr.Zero;
            if (_mainWindow != null)
            {
                var helper = new System.Windows.Interop.WindowInteropHelper(_mainWindow);
                mainHwnd = helper.Handle;
            }
            _clipboardService.Start(mainHwnd);
        }

        private void RefreshClipboardHistoryUI()
        {
            if (_clipboardHistoryContainer == null || _clipboardService == null) return;
            _clipboardHistoryContainer.Children.Clear();

            if (_clipboardService.ClipboardHistory.Count == 0)
            {
                _clipboardHistoryContainer.Children.Add(new Emoji.Wpf.TextBlock
                {
                    Text = Framework.Lang.T("nativePanel.noRecordsContentAppears"),
                    Foreground = (Brush)Application.Current.FindResource("BrushTextMuted"),
                    FontSize = (double)Application.Current.FindResource("FontSizeTiny"),
                    Margin = new Thickness(4)
                });
                return;
            }

            foreach (var entry in _clipboardService.ClipboardHistory)
            {
                _clipboardHistoryContainer.Children.Add(BuildClipboardHistoryItem(entry));
            }
        }

        private UIElement BuildClipboardHistoryItem(ClipboardEntry entry)
        {
            var row = new DockPanel
            {
                Margin = new Thickness(3, 1, 3, 1),
                Cursor = Cursors.Hand,
                Height = 22
            };

            // 右键菜单：从历史删除该条记录
            var histMenu = new ContextMenu();
            var histDelItem = new MenuItem { Header = Framework.Lang.T("nativePanel.deleteFromHistory") };
            histDelItem.Click += (s, e) => _clipboardService?.RemoveEntry(entry);
            histMenu.Items.Add(histDelItem);
            row.ContextMenu = histMenu;

            // 内容类型图标
            string icon = ClipboardService.GetContentTypeIcon(entry.ContentType);
            string timeStr = entry.Time.ToString("HH:mm:ss");
            var iconText = new Emoji.Wpf.TextBlock
            {
                Text = icon,
                FontSize = 12,
                Foreground = ClipboardService.GetContentTypeColor(entry.ContentType),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0),
                ToolTip = timeStr
            };
            DockPanel.SetDock(iconText, Dock.Left);
            row.Children.Add(iconText);

            // 复制按钮（悬停显示）
            var copyBtn = new Button
            {
                Content = "⎘",
                Width = 20, Height = 20,
                Background = Brushes.Transparent,
                Foreground = (Brush)FindResource("BrushTextMuted"),
                BorderThickness = new Thickness(0),
                FontSize = 12,
                Padding = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = Framework.Lang.T("common.copyToClipboard"),
                Visibility = Visibility.Collapsed
            };
            DockPanel.SetDock(copyBtn, Dock.Right);
            row.Children.Add(copyBtn);

            row.MouseEnter += (s, e) => copyBtn.Visibility = Visibility.Visible;
            row.MouseLeave += (s, e) => copyBtn.Visibility = Visibility.Collapsed;

            // 文本内容
            string displayText = entry.Text;
            if (entry.ContentType == ClipboardContentType.Text)
            {
                int newline = displayText.IndexOfAny(new char[] { '\n', '\r' });
                if (newline >= 0) displayText = displayText.Substring(0, newline) + "…";
            }
            if (displayText.Length > 30) displayText = displayText.Substring(0, 30) + "…";

            var textBlock = new Emoji.Wpf.TextBlock
            {
                Text = displayText,
                FontSize = 11,
                Foreground = (Brush)Application.Current.FindResource("BrushTextMain"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = entry.Text.Length > 200 ? entry.Text.Substring(0, 200) + "..." : entry.Text
            };
            row.Children.Add(textBlock);

            // 点击复制逻辑
            var text = entry.Text;
            var filePaths = entry.FilePaths;
            var contentType = entry.ContentType;

            Action doCopy = () =>
            {
                try
                {
                    if (contentType == ClipboardContentType.File && filePaths != null && filePaths.Count > 0)
                    {
                        var sc = new StringCollection();
                        sc.AddRange(filePaths.ToArray());
                        Clipboard.SetFileDropList(sc);
                    }
                    else
                    {
                        Clipboard.SetText(text);
                    }
                }
                catch { }
            };

            copyBtn.Click += (s, e) => { doCopy(); e.Handled = true; };
            row.MouseLeftButtonUp += (s, e) => { if (!e.Handled) doCopy(); };

            // 拖拽到「剪贴板收藏」卡片：按住移动超过阈值发起拖拽（单击仍为复制）
            Point? dragStart = null;
            row.MouseLeftButtonDown += (s, e) => { dragStart = e.GetPosition(null); };
            row.MouseMove += (s, e) =>
            {
                if (dragStart == null || e.LeftButton != MouseButtonState.Pressed) return;
                var pos = e.GetPosition(null);
                if (Math.Abs(pos.X - dragStart.Value.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(pos.Y - dragStart.Value.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                dragStart = null;
                var data = new DataObject();
                data.SetData(ClipboardDragFormat, entry);
                data.SetText(entry.Text);
                DragDrop.DoDragDrop(row, data, DragDropEffects.Copy);
            };

            return row;
        }

        /// <summary>侧边弹窗：列出最近最多 50 条剪贴板记录（点击复制、右键删除，实时刷新）</summary>
        private void ShowClipboardHistoryPopup(UIElement placementTarget)
        {
            // 已打开则先关闭旧弹窗
            if (_clipboardHistoryPopup != null)
            {
                _clipboardHistoryPopup.IsOpen = false;
                _clipboardHistoryPopup = null;
            }

            EnsureClipboardServiceStarted();

            var listPanel = new StackPanel();

            Action rebuild = () =>
            {
                listPanel.Children.Clear();
                var history = _clipboardService?.ClipboardHistory;
                if (history == null || history.Count == 0)
                {
                    listPanel.Children.Add(new Emoji.Wpf.TextBlock
                    {
                        Text = Framework.Lang.T("nativePanel.noRecordsContentAppears"),
                        Foreground = (Brush)FindResource("BrushTextMuted"),
                        FontSize = (double)FindResource("FontSizeTiny"),
                        Margin = new Thickness(4)
                    });
                    return;
                }
                foreach (var entry in history.Take(50))
                    listPanel.Children.Add(BuildClipboardHistoryItem(entry));
            };
            rebuild();

            // 弹窗打开期间实时刷新（剪贴板事件在非 UI 线程触发，需调度）
            Action onChanged = () => Dispatcher.BeginInvoke(rebuild, DispatcherPriority.Background);
            if (_clipboardService != null)
                _clipboardService.ClipboardChanged += onChanged;

            // 停靠左缘→弹窗在右；停靠右缘→弹窗在左
            var placement = _mainWindow != null && _mainWindow.DockSide == DockEdge.Right
                ? PlacementMode.Left : PlacementMode.Right;

            var popup = new Popup
            {
                PlacementTarget = placementTarget,
                Placement = placement,
                StaysOpen = false, // 点击弹窗外自动关闭
                AllowsTransparency = true
            };
            popup.Closed += (s, e) =>
            {
                if (_clipboardService != null)
                    _clipboardService.ClipboardChanged -= onChanged;
                _clipboardHistoryPopup = null;
            };

            var scroll = new ScrollViewer
            {
                Width = 340,
                MaxHeight = 480,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = listPanel
            };

            popup.Child = new Border
            {
                Background = (Brush)FindResource("BrushDialogBG"),
                BorderBrush = (Brush)FindResource("BrushBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = Services.ThemeTokens.Radius(8),
                Padding = new Thickness(8),
                Margin = new Thickness(10), // 为阴影留出空间
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 20,
                    ShadowDepth = 4,
                    Opacity = 0.5,
                    Color = Colors.Black
                },
                Child = scroll
            };
            popup.IsOpen = true;
            _clipboardHistoryPopup = popup;
        }

        #endregion

        #endregion

        #region 添加卡片菜单事件

        /// <summary>根据处理方法名调用对应的添加卡片处理函数（供 AddCardDialog 使用）</summary>
        internal void InvokeAddCardHandler(string handlerName)
        {
            var args = new RoutedEventArgs();
            switch (handlerName)
            {
                case "AddGroupPanel_Click": AddGroupPanel_Click(this, args); break;
                case "AddQuickGroupPanel_Click": AddQuickGroupPanel_Click(this, args); break;
                case "AddStickyNotesPanel_Click": AddStickyNotesPanel_Click(this, args); break;
                case "AddTodoPanel_Click": AddTodoPanel_Click(this, args); break;
                case "AddClipboardPanel_Click": AddClipboardPanel_Click(this, args); break;
                case "AddSystemMonitorPanel_Click": AddSystemMonitorPanel_Click(this, args); break;
                case "AddScreenTimePanel_Click": AddScreenTimePanel_Click(this, args); break;
                case "AddFileAreaPanel_Click": AddFileAreaPanel_Click(this, args); break;
                case "AddDataDashboard_Click": AddDataDashboard_Click(this, args); break;
                case "AddTimerPanel_Click": AddTimerPanel_Click(this, args); break;
                case "AddCountdownPanel_Click": AddCountdownPanel_Click(this, args); break;
                case "AddPomodoroPanel_Click": AddPomodoroPanel_Click(this, args); break;
                case "AddSignalLightPanel_Click": AddSignalLightPanel_Click(this, args); break;
                case "AddCheckInPanel_Click": AddCheckInPanel_Click(this, args); break;
                case "AddDailyActivityPanel_Click": AddDailyActivityPanel_Click(this, args); break;
                case "AddCalendarPanel_Click": AddCalendarPanel_Click(this, args); break;
                case "AddFriendPanel_Click": AddFriendPanel_Click(this, args); break;
                case "AddWebBaiduPanel_Click": AddWebBaiduPanel_Click(this, args); break;
                case "AddFromTeamLibrary_Click": AddFromTeamLibrary_Click(this, args); break;
            }
        }

        /// <summary>显示添加卡片对话框</summary>
        private void ShowAddCardDialog()
        {
            var dialog = new AddCardDialog(handlerName => InvokeAddCardHandler(handlerName))
            {
                Owner = Window.GetWindow(this)
            };
            dialog.ShowDialog();
        }

        private void AddPanel(PanelType type)
        {
            if (_currentWindowConfig == null || _configManager == null) return;
            var newPanel = new PanelItem { Type = type };
            // 新面板初始化为空，避免触发全局迁移
            if (type == PanelType.StickyNotes)
                newPanel.StickyNotes = new List<StickyNote>();
            else if (type == PanelType.TodoList)
                newPanel.TodoItems = new List<TodoItem>();

            // 保持当前模式：不自动开启编辑模式（需要拖拽调序/调高时由用户手动开启）

            AddTopLevelPanel(newPanel);
        }

        private void AddQuickGroupPanel_Click(object sender, RoutedEventArgs e)
        {
            if (_currentWindowConfig == null || _configManager == null) return;

            var menuItem = sender as UIElement ?? this;

            // 先输入分组名称，再创建对应的快捷方式面板（面板即分组，数据为面板自有）
            var name = ShowGroupNameDialog();
            if (string.IsNullOrEmpty(name)) return;

            var newPanel = new PanelItem
            {
                Type = PanelType.QuickGroup,
                QuickGroupName = name,
                QuickColumns = 2,
                QuickItems = new List<QuickItem>()
            };
            _currentWindowConfig.Panels.Add(newPanel);

            _configManager.Save();
            RenderPanels();

            // 延迟弹出添加项菜单（重绘后 _quickGroupUIService 已指向新面板）
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _quickGroupUIService?.ShowAddShortcutMenuForGroup(menuItem, newPanel.Id);
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        /// <summary>轻量级分组名称输入对话框，返回分组名；取消返回 null</summary>
        private string? ShowGroupNameDialog()
        {
            string? resultName = null;
            var dialog = new Window
            {
                Title = Framework.Lang.T("nativePanel.newShortcut"),
                Width = 340, Height = 170,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                Background = (Brush)FindResource("BrushDialogBG"),
                Foreground = (Brush)FindResource("BrushTextMain"),
                Owner = _mainWindow
            };
            dialog.SourceInitialized += (s, ev) => App.UpdateWindowDwmTheme(dialog);

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var namePanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 15, 10, 5) };
            namePanel.Children.Add(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.shortcutGroupName"), Foreground = (Brush)FindResource("BrushTextMain"), VerticalAlignment = VerticalAlignment.Center, Width = 60 });
            var nameBox = new TextBox { Width = 220, Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle") };
            namePanel.Children.Add(nameBox);
            Grid.SetRow(namePanel, 0);
            grid.Children.Add(namePanel);

            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(10, 15, 10, 10) };
            var okBtn = new Button { Content = Framework.Lang.T("common.ok"), Width = 70, Margin = new Thickness(0, 0, 10, 0), Style = (Style)Application.Current.FindResource("PrimaryButtonStyle") };
            var cancelBtn = new Button { Content = Framework.Lang.T("common.cancel"), Width = 70, Style = (Style)Application.Current.FindResource("StandardButtonStyle") };
            okBtn.Click += (s, ev) =>
            {
                string name = nameBox.Text.Trim();
                if (string.IsNullOrEmpty(name)) { MessageBox.Show(Framework.Lang.T("nativePanel.pleaseEnterAShortcut")); return; }
                resultName = name;
                dialog.Close();
            };
            cancelBtn.Click += (s, ev) => dialog.Close();
            btnPanel.Children.Add(okBtn); btnPanel.Children.Add(cancelBtn);
            Grid.SetRow(btnPanel, 1);
            grid.Children.Add(btnPanel);

            dialog.Content = grid;
            dialog.ShowDialog();
            return resultName;
        }
        private void AddGroupPanel_Click(object sender, RoutedEventArgs e)
        {
            if (_currentWindowConfig == null || _configManager == null) return;
            AddTopLevelPanel(new PanelItem
            {
                Type = PanelType.Group,
                Title = Framework.Lang.T("nativePanel.newGroup"),
                ChildPanels = new List<PanelItem>(),
                IsExpanded = true
            });
        }

        private void AddModuleToGroup(PanelItem groupItem, PanelType type, int insertIndex = -1)
        {
            groupItem.ChildPanels ??= new List<PanelItem>();

            PanelItem newPanelItem;
            if (type == PanelType.Timer)
            {
                // 计时器支持 0-n 个：新建卡片时默认带 1 个，避免空卡片
                newPanelItem = new PanelItem 
                { 
                    Type = PanelType.Timer,
                    TimerItems = new List<TimerItem> { new TimerItem() },  // 默认 1 个计时器
                    SkipWrapper = true  // ✅ 标记跳过外层容器
                };
            }
            else if (type == PanelType.Countdown)
            {
                newPanelItem = new PanelItem
                {
                    Type = PanelType.Countdown,
                    CountdownItems = new List<CountdownItem>(),
                    SkipWrapper = true
                };
            }
            else if (type == PanelType.Pomodoro)
            {
                newPanelItem = new PanelItem
                {
                    Type = PanelType.Pomodoro,
                    Pomodoro = new PomodoroSettings(),
                    SkipWrapper = true
                };
            }
            else
            {
                newPanelItem = new PanelItem { Type = type };
                // 新面板初始化为空，避免触发全局迁移
                if (type == PanelType.StickyNotes)
                    newPanelItem.StickyNotes = new List<StickyNote>();
                else if (type == PanelType.TodoList)
                    newPanelItem.TodoItems = new List<TodoItem>();
            }

            InsertChildPanel(groupItem, newPanelItem, insertIndex);
            _configManager?.Save();
            RenderPanels();
        }

        /// <summary>向分组插入子面板：insertIndex >= 0 时插入到指定位置，否则追加到末尾</summary>
        private static void InsertChildPanel(PanelItem groupItem, PanelItem child, int insertIndex)
        {
            groupItem.ChildPanels ??= new List<PanelItem>();
            if (insertIndex >= 0 && insertIndex < groupItem.ChildPanels.Count)
                groupItem.ChildPanels.Insert(insertIndex, child);
            else
                groupItem.ChildPanels.Add(child);
        }

        private void AddStickyNotesPanel_Click(object sender, RoutedEventArgs e) => AddPanel(PanelType.StickyNotes);
        private void AddTodoPanel_Click(object sender, RoutedEventArgs e) => AddPanel(PanelType.TodoList);
        private void AddClipboardPanel_Click(object sender, RoutedEventArgs e) => AddPanel(PanelType.Clipboard);
        private void AddSystemMonitorPanel_Click(object sender, RoutedEventArgs e) => AddPanel(PanelType.SystemMonitor);
        private void AddUsageStatsPanel_Click(object sender, RoutedEventArgs e) => AddPanel(PanelType.UsageStats);
        private void AddAIChatPanel_Click(object sender, RoutedEventArgs e) => AddPanel(PanelType.AIChat);
        private void AddFileAreaPanel_Click(object sender, RoutedEventArgs e) => AddPanel(PanelType.FileArea);
        private void AddClipboardHistoryPanel_Click(object sender, RoutedEventArgs e) => AddPanel(PanelType.ClipboardHistory);
        private void AddImageCarouselPanel_Click(object sender, RoutedEventArgs e) => AddPanel(PanelType.ImageCarousel);
        private void AddDailyActivityPanel_Click(object sender, RoutedEventArgs e) => AddPanel(PanelType.DailyActivity);
        private void AddCalendarPanel_Click(object sender, RoutedEventArgs e) => AddPanel(PanelType.Calendar);
        private void AddScreenTimePanel_Click(object sender, RoutedEventArgs e) => AddPanel(PanelType.ScreenTime);
        private void AddWebBaiduPanel_Click(object sender, RoutedEventArgs e) => AddPanel(PanelType.WebBaidu);

        /// <summary>打开团队卡片库，选择团队共享卡片添加到当前窗口（数据共享互通）</summary>
        private void AddFromTeamLibrary_Click(object sender, RoutedEventArgs e)
        {
            var app = (App)Application.Current;
            if (string.IsNullOrEmpty(app.AppSettings.AccountToken))
            {
                MessageBox.Show(Framework.Lang.T("nativePanel.loginRequiredTeamLibrary"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var window = new SideDesk.Windows.TeamLibraryWindow { Owner = Window.GetWindow(this) };
            window.OnAddItem = panel =>
            {
                if (_currentWindowConfig == null || _configManager == null) return;
                AddTopLevelPanel(panel);
            };
            window.Show();
        }

        /// <summary>插件子菜单展开时动态填充已加载的插件列表</summary>
        private void AddPluginMenu_SubmenuOpened(object sender, RoutedEventArgs e)
        {
            var menu = sender as MenuItem;
            if (menu == null) return;
            menu.Items.Clear();

            var plugins = PluginLoaderService.Instance.Plugins;
            if (plugins.Count == 0)
            {
                menu.Items.Add(new MenuItem { Header = Framework.Lang.T("nativePanel.noLoadedPlugins"), IsEnabled = false });
                return;
            }

            foreach (var p in plugins)
            {
                var mi = new MenuItem { Header = $"{p.Config.Icon} {p.Config.DisplayName}" };
                var pluginId = p.Config.Id;
                mi.Click += (s, ev) => AddPluginPanel(pluginId);
                menu.Items.Add(mi);
            }
        }

        /// <summary>添加插件面板到当前窗口</summary>
        private void AddPluginPanel(string pluginId)
        {
            if (_currentWindowConfig == null || _configManager == null) return;
            var plugin = PluginLoaderService.Instance.GetPlugin(pluginId);
            var newPanel = new PanelItem
            {
                Type = PanelType.Plugin,
                PluginId = pluginId,
                Title = plugin != null ? $"{plugin.Config.Icon} {plugin.Config.DisplayName}" : null
            };
            AddTopLevelPanel(newPanel);
        }
        private void AddDataDashboard_Click(object sender, RoutedEventArgs e)
        {
            if (_currentWindowConfig == null || _configManager == null) return;
            var newPanel = new PanelItem
            {
                Type = PanelType.DataDashboard,
                Title = Framework.Lang.T("common.dataDashboard"),
                DashboardItems = new List<DataDashboardItem>()
            };
            AddTopLevelPanel(newPanel);
        }

        /// <summary>添加数据块子菜单展开时，加载设置中的数据项（模版）列表</summary>
        private void AddDataBlockMenu_SubmenuOpened(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem menu) return;
            PopulateDataBlockMenu(menu, tpl => AddDataBlockPanel(tpl), () =>
            {
                var customItem = ShowAddDashboardItemDialog();
                if (customItem != null)
                {
                    if (_currentWindowConfig == null || _configManager == null) return;
                    var newPanel = new PanelItem
                    {
                        Type = PanelType.DataDashboard,
                        Title = Framework.Lang.T("common.dataDashboard"),
                        DashboardItems = new List<DataDashboardItem>(customItem)
                    };
                    AddTopLevelPanel(newPanel);
                    Services.DataPollingService.Instance.SyncFromConfigs(_configManager);
                    PromptDataConnectionModeIfNeeded();
                }
            });
        }

        /// <summary>用设置中的数据模版填充指定子菜单；点击项时回调 onClick；onCustomClick 为「定制数据块」回调</summary>
        private void PopulateDataBlockMenu(MenuItem menu, Action<Models.DataTemplate> onClick, Action? onCustomClick = null)
        {
            menu.Items.Clear();
            var templates = DataTemplateManager.Load().Templates;
            if (templates.Count == 0)
            {
                menu.Items.Add(new MenuItem { Header = Framework.Lang.T("nativePanel.noDataItemsAddInSettings"), IsEnabled = false });
                if (onCustomClick != null)
                {
                    menu.Items.Add(new Separator());
                    var customMi = new MenuItem { Header = Framework.Lang.T("nativePanel.customDataBlock") };
                    customMi.Click += (s, ev) => onCustomClick();
                    menu.Items.Add(customMi);
                }
                AppendDataTemplateMarketEntry(menu);
                return;
            }
            foreach (var tpl in templates)
            {
                var header = string.IsNullOrEmpty(tpl.DisplayTag) ? tpl.Name : $"{tpl.Name}  [{tpl.DisplayTag}]";
                var mi = new MenuItem { Header = header, ToolTip = tpl.Description };
                var captured = tpl;
                mi.Click += (s, ev) => onClick(captured);
                menu.Items.Add(mi);
            }
            if (onCustomClick != null)
            {
                menu.Items.Add(new Separator());
                var customMi = new MenuItem { Header = Framework.Lang.T("nativePanel.customDataBlock") };
                customMi.Click += (s, ev) => onCustomClick();
                menu.Items.Add(customMi);
            }
            AppendDataTemplateMarketEntry(menu);
        }

        /// <summary>数据块菜单末尾追加「数据模板市场」入口：打开 web 模板市场在线选择模板并动态配置为数据卡片</summary>
        private static void AppendDataTemplateMarketEntry(MenuItem menu)
        {
            menu.Items.Add(new Separator());
            var marketMi = new MenuItem { Header = Framework.Lang.T("market.dataTemplateMarket") };
            marketMi.Click += (s, ev) => Windows.MarketWindow.Open("/data-template-market", Framework.Lang.T("market.dataTemplateMarket"));
            menu.Items.Add(marketMi);
        }

        // BuildDashboardItemsFromTemplate 已迁至 NativeModePanel.Dashboard.cs（巨类只减不增）

        /// <summary>根据模版新建一个包含单个数据项的数据看板卡片</summary>
        private void AddDataBlockPanel(Models.DataTemplate tpl)
        {
            if (_currentWindowConfig == null || _configManager == null) return;
            var newPanel = new PanelItem
            {
                Type = PanelType.DataDashboard,
                Title = Framework.Lang.T("common.dataDashboard"),
                DashboardItems = BuildDashboardItemsFromTemplate(tpl)
            };
            AddTopLevelPanel(newPanel);
            PromptDataConnectionModeIfNeeded();
        }

        /// <summary>从数据模板市场添加配置好的数据卡片（由 DataTemplateMarketBridge 本地桥在 UI 线程调用）</summary>
        public void AddDataTemplateFromMarket(Models.DataTemplate tpl)
        {
            if (_currentWindowConfig == null || _configManager == null) return;
            AddDataBlockPanel(tpl);
            Services.DataPollingService.Instance.SyncFromConfigs(_configManager);
        }

        /// <summary>市场模板唤起原生数据项配置对话框（本地桥按 tid 拉取详情后在 UI 线程调用），确认后将数据项落地到侧边栏，并存入本机模板库供设置页列出与管理</summary>
        public void ShowMarketTemplateDialog(Models.DataTemplate marketTpl)
        {
            if (_currentWindowConfig == null || _configManager == null) return;
            var item = ShowAddDashboardItemDialog(null, marketTpl);
            if (item == null) return;

            // 市场模板落地 user-templates.json：设置页「我的数据模板」据此列出（来源标签=市场）并可删除管理；
            // 同一市场模板重复添加按 Id（tid 密文）更新同一条目，不产生重复
            try
            {
                marketTpl.Source = "market";
                marketTpl.MarketPublished = false;
                Models.DataTemplateManager.Load().SaveUserTemplate(marketTpl);
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[DataTemplateMarket] failed to save market template locally: {ex.Message}");
            }

            var newPanel = new PanelItem
            {
                Type = PanelType.DataDashboard,
                Title = Framework.Lang.T("common.dataDashboard"),
                DashboardItems = new List<DataDashboardItem>(item)
            };
            AddTopLevelPanel(newPanel);
            Services.DataPollingService.Instance.SyncFromConfigs(_configManager);
            PromptDataConnectionModeIfNeeded();
        }

        /// <summary>根据模版向分组内添加一个数据看板卡片</summary>
        private void AddDataBlockToGroup(PanelItem groupItem, Models.DataTemplate tpl, int insertIndex = -1)
        {
            InsertChildPanel(groupItem, new PanelItem
            {
                Type = PanelType.DataDashboard,
                DashboardItems = BuildDashboardItemsFromTemplate(tpl)
            }, insertIndex);
            _configManager?.Save();
            RenderPanels();
            PromptDataConnectionModeIfNeeded();
        }

        /// <summary>添加数据看板卡片后弹出连接方式选择对话框（已选择过则不再弹；未选择时每会话至多弹一次）</summary>
        private void PromptDataConnectionModeIfNeeded()
        {
            if (_dashboardModePrompted) return;
            _dashboardModePrompted = true;

            var app = (App)System.Windows.Application.Current;
            if (HasChosenDataConnectionMode(app)) return;

            var owner = System.Windows.Window.GetWindow(this);
            var dlg = new DataConnectionModeDialog { Owner = owner };
            if (dlg.ShowDialog() != true) return;

            var mode = dlg.SelectedMode;
            app.AppSettings.DataConnectionMode = mode;
            app.AppSettings.DataConnectionModeChosen = true;
            app.AppSettings.Save();

            if (mode == "extension")
            {
                // 自动安装插件
                _ = Services.BrowserExtensionService.Instance.CheckAndUpdateAsync();
            }
            else
            {
                // CDP 模式：如果已安装插件则卸载
                if (Services.BrowserExtensionService.Instance.IsInstalled)
                    Services.BrowserExtensionService.Instance.Uninstall();
            }
        }

        /// <summary>判断连接方式是否已明确选择过：持久化标志，或存量证据（cdp 非默认值；插件已安装说明曾确认过插件模式）</summary>
        private static bool HasChosenDataConnectionMode(App app) =>
            app.AppSettings.DataConnectionModeChosen
            || string.Equals(app.AppSettings.DataConnectionMode, "cdp", StringComparison.OrdinalIgnoreCase)
            || Services.BrowserExtensionService.Instance.IsInstalled;

        private void AddTimerPanel_Click(object sender, RoutedEventArgs e)
        {
            if (_currentWindowConfig == null || _configManager == null) return;
            var newPanel = new PanelItem
            {
                Type = PanelType.Timer,
                Title = Framework.Lang.T("nativePanel.timer"),
                TimerItems = new List<TimerItem> { new TimerItem() }  // 默认 1 个计时器（支持 0-n）
            };
            AddTopLevelPanel(newPanel);
        }

        private void AddCountdownPanel_Click(object sender, RoutedEventArgs e)
        {
            if (_currentWindowConfig == null || _configManager == null) return;
            var newPanel = new PanelItem
            {
                Type = PanelType.Countdown,
                Title = Framework.Lang.T("nativePanel.countdown"),
                CountdownItems = new List<CountdownItem>()
            };
            AddTopLevelPanel(newPanel);
        }

        private void AddPomodoroPanel_Click(object sender, RoutedEventArgs e)
        {
            if (_currentWindowConfig == null || _configManager == null) return;
            var newPanel = new PanelItem
            {
                Type = PanelType.Pomodoro,
                Title = Framework.Lang.T("nativePanel.pomodoro"),
                Pomodoro = new PomodoroSettings()
            };
            AddTopLevelPanel(newPanel);
        }

        /// <summary>顶层「添加卡片」新面板添加到顶层（支持按右键位置插入）；分组内部添加请用 AddModuleToGroup。返回插入下标</summary>
        private int AddPanelToGroupOrTop(PanelItem newPanel)
        {
            // 若右键点击位置落在两个顶层卡片之间，则插入到该位置
            if (_pendingInsertIndex is int insertIdx)
            {
                _pendingInsertIndex = null;
                int count = _currentWindowConfig!.Panels.Count;
                if (insertIdx > 0 && insertIdx < count)
                {
                    _currentWindowConfig.Panels.Insert(insertIdx, newPanel);
                    return insertIdx;
                }
            }
            // 顶层「添加卡片」始终添加到顶层；只有在分组的右键菜单里添加才会进入分组（走 AddModuleToGroup）
            _currentWindowConfig!.Panels.Add(newPanel);
            return _currentWindowConfig.Panels.Count - 1;
        }

        /// <summary>新增顶层卡片：保存配置并增量插入 widget，不重建已有卡片（避免整 bar 闪烁/丢滚动位置）</summary>
        private void AddTopLevelPanel(PanelItem newPanel)
        {
            int index = AddPanelToGroupOrTop(newPanel);
            _configManager?.Save();
            InsertPanelWidgetIncremental(newPanel, index);
            // 增量插入不经过 RenderPanels，需显式广播：让其他显示同一 bar 的侧边栏同步出现新卡片
            BroadcastBarToOtherWindows();
        }

        private void AddSignalLightPanel_Click(object sender, RoutedEventArgs e)
        {
            if (_currentWindowConfig == null || _configManager == null) return;
            var newPanel = new PanelItem
            {
                Type = PanelType.SignalLight,
                Title = Framework.Lang.T("nativePanel.signalLight"),
                SignalLights = new List<SignalLightItem>
                {
                    new() { Color = "#FF4444", Size = 36, Icon = "", IsOn = true },
                    new() { Color = "#FFAA00", Size = 36, Icon = "", IsOn = true },
                    new() { Color = "#44CC44", Size = 36, Icon = "", IsOn = true }
                }
            };
            AddTopLevelPanel(newPanel);
        }

        private void AddCheckInPanel_Click(object sender, RoutedEventArgs e)
        {
            if (_currentWindowConfig == null || _configManager == null) return;
            var newPanel = new PanelItem
            {
                Type = PanelType.CheckIn,
                Title = Framework.Lang.T("common.checkIn"),
                CheckInColumns = 2,
                CheckInItems = new List<CheckInItem>
                {
                    new() { Text = Framework.Lang.T("nativePanel.presetDrinkWater"), Icon = "💧", Color = "#3498DB", SortIndex = 0 },
                    new() { Text = Framework.Lang.T("nativePanel.presetStandUp"), Icon = "🧍", Color = "#2ECC71", SortIndex = 1 },
                    new() { Text = Framework.Lang.T("nativePanel.presetEyeRest"), Icon = "👀", Color = "#E67E22", SortIndex = 2 }
                }
            };
            AddTopLevelPanel(newPanel);
        }

        private void AddDigitalEmployeePanel_Click(object sender, RoutedEventArgs e)
        {
            if (_currentWindowConfig == null || _configManager == null) return;
            // 默认展示全局库中前几个员工
            var defaultIds = DigitalEmployees.Employees.Take(3).Select(emp => emp.Id).ToList();
            var newPanel = new PanelItem
            {
                Type = PanelType.DigitalEmployee,
                Title = Framework.Lang.T("nativePanel.digitalEmployees"),
                DigitalEmployeeIds = defaultIds
            };
            AddTopLevelPanel(newPanel);
        }

        #endregion

        #region 数字员工面板

        private UIElement BuildDigitalEmployeeWidget(PanelItem item)
        {
            item.DigitalEmployeeIds ??= new List<string>();
            var columns = Math.Clamp(item.DigitalEmployeeColumns <= 0 ? 3 : item.DigitalEmployeeColumns, 1, 5);

            var container = new StackPanel();

            // 按卡片指定的 Id 顺序取出存在的员工
            var shown = item.DigitalEmployeeIds
                .Select(id => DigitalEmployees.GetById(id))
                .Where(emp => emp != null)
                .Cast<DigitalEmployee>()
                .ToList();

            if (shown.Count == 0)
            {
                container.Children.Add(new Emoji.Wpf.TextBlock
                {
                    Text = Framework.Lang.T("nativePanel.noEmployeeSelectedClick"),
                    Foreground = (Brush)FindResource("BrushTextMuted"),
                    FontSize = 12,
                    Opacity = 0.7,
                    Margin = new Thickness(2, 2, 0, 2)
                });
            }
            else
            {
                var grid = new WrapPanel { Orientation = Orientation.Horizontal };
                foreach (var emp in shown)
                    grid.Children.Add(CreateEmployeeCard(emp, columns));
                container.Children.Add(grid);
            }

            // 基于 ModuleControl 基础组件包装
            var module = CreateModuleControl(Framework.Lang.T("nativePanel.digitalEmployees"), item);

            // 管理数字员工
            var manageMi = new MenuItem { Header = Framework.Lang.T("nativePanel.manageDigitalEmployees") };
            manageMi.Click += (s, e) => OpenDigitalEmployeeManager();
            module.AddCustomMenuItem(manageMi);

            // 选择展示员工（子菜单勾选）
            var selectMi = new MenuItem { Header = Framework.Lang.T("nativePanel.selectEmployeeToDisplay") };
            selectMi.SubmenuOpened += (s, e) => PopulateEmployeeSelectMenu(selectMi, item);
            PopulateEmployeeSelectMenu(selectMi, item);
            module.AddCustomMenuItem(selectMi);

            // 每排列数
            var columnsMi = new MenuItem { Header = Framework.Lang.T("nativePanel.itemsPerRow") };
            for (int c = 1; c <= 5; c++)
            {
                int cc = c;
                var cmi = new MenuItem { Header = cc.ToString(), IsCheckable = true, IsChecked = columns == cc };
                cmi.Click += (s, e) =>
                {
                    item.DigitalEmployeeColumns = cc;
                    _configManager?.Save();
                    RenderPanels();
                };
                columnsMi.Items.Add(cmi);
            }
            module.AddCustomMenuItem(columnsMi);

            module.SetContent(container);
            return module;
        }

        /// <summary>创建单个员工卡片（头像 + 名字），点击弹出详情</summary>
        private FrameworkElement CreateEmployeeCard(DigitalEmployee emp, int columns)
        {
            var card = new StackPanel
            {
                Width = columns switch { 1 => 150, 2 => 88, 3 => 60, 4 => 46, _ => 38 },
                Margin = new Thickness(4, 4, 4, 8),
                HorizontalAlignment = HorizontalAlignment.Center,
                Cursor = Cursors.Hand
            };

            double avatarSize = columns switch { 1 => 48, 2 => 44, 3 => 40, 4 => 36, _ => 30 };

            var avatarBorder = new Border
            {
                Width = avatarSize,
                Height = avatarSize,
                CornerRadius = new CornerRadius(avatarSize / 2),
                Background = (Brush)FindResource("BrushAccent"),
                HorizontalAlignment = HorizontalAlignment.Center
            };

            if (!string.IsNullOrWhiteSpace(emp.AvatarPath) && System.IO.File.Exists(emp.AvatarPath))
            {
                try
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(emp.AvatarPath);
                    bmp.EndInit();
                    avatarBorder.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
                }
                catch
                {
                    avatarBorder.Child = CreateAvatarFallbackText(emp, avatarSize);
                }
            }
            else
            {
                avatarBorder.Child = CreateAvatarFallbackText(emp, avatarSize);
            }

            card.Children.Add(avatarBorder);

            var nameBlock = new Emoji.Wpf.TextBlock
            {
                Text = emp.Name,
                FontSize = columns >= 4 ? 10 : 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Foreground = (Brush)FindResource("BrushTextMain"),
                Margin = new Thickness(0, 4, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 140
            };
            card.Children.Add(nameBlock);

            if (columns <= 2 && !string.IsNullOrWhiteSpace(emp.Role))
            {
                card.Children.Add(new Emoji.Wpf.TextBlock
                {
                    Text = emp.Role,
                    FontSize = FS(10),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                    Foreground = (Brush)FindResource("BrushTextMuted"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 140
                });
            }

            var tooltip = CreateEmployeeStatusTooltip(emp, out var statusDot, out var statusText);
            card.ToolTip = tooltip;
            card.MouseEnter += async (s, e) =>
            {
                // 悬停时从后端获取最新状态（我的员工列表）
                var remote = await Services.DigitalEmployeeApiService.Instance.GetMyListAsync();
                if (remote == null) return;
                var match = remote.FirstOrDefault(r => r.Name == emp.Name);
                if (match == null) return;
                await Dispatcher.InvokeAsync(() =>
                {
                    var color = match.Status switch
                    {
                        "online" => (Color)ColorConverter.ConvertFromString("#22C55E"),
                        "busy" => (Color)ColorConverter.ConvertFromString("#F59E0B"),
                        _ => (Color)ColorConverter.ConvertFromString("#9CA3AF")
                    };
                    statusDot.Fill = new SolidColorBrush(color);
                    statusText.Text = match.StatusText;
                    statusText.Foreground = new SolidColorBrush(color);
                });
            };
            card.MouseLeftButtonUp += (s, e) => OpenDigitalEmployeeWebPage(emp);

            return card;
        }

        private Emoji.Wpf.TextBlock CreateAvatarFallbackText(DigitalEmployee emp, double avatarSize) => new()
        {
            Text = emp.AvatarFallback,
            Foreground = Brushes.White,
            FontSize = avatarSize * 0.42,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        /// <summary>填充“选择展示员工”子菜单（全局员工列表勾选）</summary>
        private void PopulateEmployeeSelectMenu(MenuItem menu, PanelItem item)
        {
            menu.Items.Clear();
            item.DigitalEmployeeIds ??= new List<string>();
            var all = DigitalEmployees.Employees;
            if (all.Count == 0)
            {
                menu.Items.Add(new MenuItem { Header = Framework.Lang.T("nativePanel.noEmployeesPleaseAdd"), IsEnabled = false });
                return;
            }
            foreach (var emp in all)
            {
                var mi = new MenuItem
                {
                    Header = string.IsNullOrWhiteSpace(emp.Role) ? emp.Name : $"{emp.Name}  [{emp.Role}]",
                    IsCheckable = true,
                    IsChecked = item.DigitalEmployeeIds.Contains(emp.Id),
                    StaysOpenOnClick = true
                };
                var captured = emp;
                mi.Click += (s, e) =>
                {
                    if (mi.IsChecked)
                    {
                        if (!item.DigitalEmployeeIds.Contains(captured.Id))
                            item.DigitalEmployeeIds.Add(captured.Id);
                    }
                    else
                    {
                        item.DigitalEmployeeIds.Remove(captured.Id);
                    }
                    _configManager?.Save();
                    RenderPanels();
                };
                menu.Items.Add(mi);
            }
        }

        /// <summary>打开数字员工管理窗口</summary>
        private void OpenDigitalEmployeeManager()
        {
            var win = new DigitalEmployeeWindow(DigitalEmployees)
            {
                Owner = Window.GetWindow(this),
                OnChanged = () => RenderPanels()
            };
            win.ShowDialog();
            RenderPanels();
        }

        /// <summary>展示员工详情弹窗</summary>
        private void ShowEmployeeInfoDialog(DigitalEmployee emp)
        {
            var dialog = new Window
            {
                Title = emp.Name,
                Width = 340,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = Window.GetWindow(this),
                Background = (Brush)FindResource("BrushDialogBG"),
                Foreground = (Brush)FindResource("BrushTextMain"),
                ResizeMode = ResizeMode.NoResize
            };
            dialog.SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(dialog, App.IsCurrentThemeLight());

            var root = new StackPanel { Margin = new Thickness(20) };

            // 头像 + 名字 + 职位
            var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };
            var avatarBorder = new Border
            {
                Width = 56, Height = 56, CornerRadius = new CornerRadius(28),
                Background = (Brush)FindResource("BrushAccent"), Margin = new Thickness(0, 0, 14, 0)
            };
            if (!string.IsNullOrWhiteSpace(emp.AvatarPath) && System.IO.File.Exists(emp.AvatarPath))
            {
                try
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(emp.AvatarPath);
                    bmp.EndInit();
                    avatarBorder.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
                }
                catch { avatarBorder.Child = CreateAvatarFallbackText(emp, 56); }
            }
            else avatarBorder.Child = CreateAvatarFallbackText(emp, 56);
            top.Children.Add(avatarBorder);

            var nameCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            nameCol.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = emp.Name, FontSize = FS(18), FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource("BrushTextMain")
            });
            if (!string.IsNullOrWhiteSpace(emp.Role) || !string.IsNullOrWhiteSpace(emp.Department))
            {
                var sub = string.Join(" · ", new[] { emp.Role, emp.Department }.Where(x => !string.IsNullOrWhiteSpace(x)));
                nameCol.Children.Add(new Emoji.Wpf.TextBlock
                {
                    Text = sub, FontSize = 12, Foreground = (Brush)FindResource("BrushTextMuted"),
                    Margin = new Thickness(0, 4, 0, 0)
                });
            }
            top.Children.Add(nameCol);
            root.Children.Add(top);

            void AddInfoRow(string label, string value)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                var row = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
                row.Children.Add(new TextBlock
                {
                    Text = label, FontSize = 11, FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("BrushTextMuted"), Margin = new Thickness(0, 0, 0, 2)
                });
                row.Children.Add(new TextBlock
                {
                    Text = value, FontSize = 13, TextWrapping = TextWrapping.Wrap,
                    Foreground = (Brush)FindResource("BrushTextMain")
                });
                root.Children.Add(row);
            }

            AddInfoRow(Framework.Lang.T("digitalEmployee.skills"), emp.Skills);
            AddInfoRow(Framework.Lang.T("digitalEmployee.contact"), emp.Contact);
            AddInfoRow(Framework.Lang.T("digitalEmployee.bioResponsibilities"), emp.Description);

            dialog.Content = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = 480,
                Content = root
            };
            dialog.ShowDialog();
        }

        /// <summary>创建员工悬停状态浮窗（显示头像、姓名、职位、状态指示）</summary>
        private ToolTip CreateEmployeeStatusTooltip(DigitalEmployee emp, out System.Windows.Shapes.Ellipse statusDot, out TextBlock statusText)
        {
            var statusColor = emp.Status switch
            {
                "online" => (Color)ColorConverter.ConvertFromString("#22C55E"),
                "busy" => (Color)ColorConverter.ConvertFromString("#F59E0B"),
                "offline" => (Color)ColorConverter.ConvertFromString("#9CA3AF"),
                _ => (Color)ColorConverter.ConvertFromString("#22C55E")
            };

            var panel = new StackPanel { Margin = new Thickness(2) };

            // 第一行：头像 + 姓名/职位
            var top = new StackPanel { Orientation = Orientation.Horizontal };
            var avatar = new Border
            {
                Width = 36, Height = 36, CornerRadius = new CornerRadius(18),
                Background = (Brush)FindResource("BrushAccent"),
                Margin = new Thickness(0, 0, 10, 0)
            };
            if (!string.IsNullOrWhiteSpace(emp.AvatarPath) && System.IO.File.Exists(emp.AvatarPath))
            {
                try
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(emp.AvatarPath);
                    bmp.EndInit();
                    avatar.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
                }
                catch { avatar.Child = CreateAvatarFallbackText(emp, 36); }
            }
            else avatar.Child = CreateAvatarFallbackText(emp, 36);
            top.Children.Add(avatar);

            var nameCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            nameCol.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = emp.Name, FontSize = FS(14), FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("BrushTextMain")
            });
            if (!string.IsNullOrWhiteSpace(emp.Role) || !string.IsNullOrWhiteSpace(emp.Department))
            {
                var sub = string.Join(" · ", new[] { emp.Role, emp.Department }.Where(x => !string.IsNullOrWhiteSpace(x)));
                nameCol.Children.Add(new Emoji.Wpf.TextBlock
                {
                    Text = sub, FontSize = 11, Foreground = (Brush)FindResource("BrushTextMuted"),
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }
            top.Children.Add(nameCol);
            panel.Children.Add(top);

            // 第二行：状态指示（悬停时从后端实时刷新）
            var statusRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 10, 0, 0)
            };
            statusDot = new System.Windows.Shapes.Ellipse
            {
                Width = 8, Height = 8,
                Fill = new SolidColorBrush(statusColor),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            statusRow.Children.Add(statusDot);
            statusText = new TextBlock
            {
                Text = emp.StatusText,
                FontSize = 12,
                Foreground = new SolidColorBrush(statusColor),
                VerticalAlignment = VerticalAlignment.Center
            };
            statusRow.Children.Add(statusText);
            panel.Children.Add(statusRow);

            // 第三行：技能摘要（如有）
            if (!string.IsNullOrWhiteSpace(emp.Skills))
            {
                panel.Children.Add(new TextBlock
                {
                    Text = Framework.Lang.TF("nativePanel.skills", emp.Skills),
                    FontSize = 11,
                    Foreground = (Brush)FindResource("BrushTextMuted"),
                    Margin = new Thickness(0, 6, 0, 0),
                    MaxWidth = 220,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            // 提示点击打开详情
            panel.Children.Add(new TextBlock
            {
                Text = Framework.Lang.T("nativePanel.openBackendHint"),
                FontSize = FS(10),
                Foreground = (Brush)FindResource("BrushTextMuted"),
                Opacity = 0.7,
                Margin = new Thickness(0, 8, 0, 0)
            });

            return new ToolTip
            {
                Content = panel,
                Background = (Brush)FindResource("BrushDialogBG"),
                BorderBrush = (Brush)FindResource("BrushBorder"),
                Padding = new Thickness(12, 10, 12, 10),
                Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint,
                HorizontalOffset = 12,
                VerticalOffset = 12
            };
        }

        /// <summary>打开数字员工 Web 后台页面（WebView2 窗口）</summary>
        private void OpenDigitalEmployeeWebPage(DigitalEmployee emp)
        {
            var win = new SideDesk.Windows.DigitalEmployeeWebWindow(emp);
            win.Show();
        }

        #endregion

        #region 窗口展开/收缩

        /// <summary>展开面板（增加宽度）</summary>
        public void Expand()
        {
            if (_isExpanded || _mainWindow == null) return;
            _originalWidth = _mainWindow.Width;
            _isExpanded = true;
            RequestWidthChange?.Invoke(_originalWidth + EXPAND_WIDTH);
        }

        /// <summary>收缩面板（恢复宽度）</summary>
        public void Collapse()
        {
            if (!_isExpanded) return;
            _isExpanded = false;
            RequestWidthChange?.Invoke(_originalWidth);
        }

        public bool IsExpanded => _isExpanded;

        #endregion

        #region 每日活跃面板

        /// <summary>活跃分钟数 → 等级 0~4</summary>
        private int GetActivityLevel(double minutes)
        {
            if (minutes <= 0) return 0;
            if (minutes < 30) return 1;
            if (minutes < 120) return 2;
            if (minutes < 240) return 3;
            return 4;
        }

        /// <summary>活跃等级 → 格子颜色（绿色渐变，0 级使用主题边框色以适配亮/暗主题）</summary>
        private Brush GetActivityLevelBrush(int level) => level switch
        {
            1 => new SolidColorBrush(Color.FromRgb(0x0E, 0x44, 0x29)),
            2 => new SolidColorBrush(Color.FromRgb(0x00, 0x6D, 0x32)),
            3 => new SolidColorBrush(Color.FromRgb(0x26, 0xA6, 0x41)),
            4 => new SolidColorBrush(Color.FromRgb(0x39, 0xD3, 0x53)),
            _ => (Brush)FindResource("BrushBorder")
        };

        /// <summary>视图模式定义：显示名 → 存储键</summary>
        private static readonly (string Label, string Key)[] DailyActivityViews =
        {
            (Framework.Lang.T("nativePanel.thisMonth"), "Month"),
            (Framework.Lang.T("common.today"), "Today"),
            (Framework.Lang.T("nativePanel.thisWeek"), "Week")
        };

        /// <summary>每日活跃取数统一入口：screen=本地屏幕使用分钟，其他类型=服务端独立数据（缓存，未缓存返回 null）</summary>
        private double? GetDailyActivityValue(string? corpId, string type, DateTime date)
        {
            if (type == "screen")
                return SideDesk.Windows.WindowUsageStats.GetActiveMinutesForDate(date);
            return Services.DailyActivityService.Instance.TryGetCachedValue(corpId, type, date);
        }

        /// <summary>每日活跃数值展示文字：screen=时长格式，其他类型=纯数字</summary>
        private static string FormatDailyActivityValue(string type, double value)
            => type == "screen"
                ? SideDesk.Windows.WindowUsageStats.FormatDuration(TimeSpan.FromMinutes(value), showSeconds: false)
                : value.ToString("0.##");

        /// <summary>当前窗口的每日活跃作用域（团队窗口=团队，否则个人）</summary>
        private string? GetDailyActivityCorpId()
            => _currentWindowConfig?.OwnerType == "team" ? _currentWindowConfig?.CorpId : null;

        /// <summary>确保服务端每日活跃数据已缓存（异步拉取，到达后重绘）</summary>
        private void EnsureDailyActivityLoaded(string? corpId, string type, DateTime start, DateTime end)
        {
            _ = LoadDailyActivityAsync(corpId, type, start, end);
        }

        private async System.Threading.Tasks.Task LoadDailyActivityAsync(string? corpId, string type, DateTime start, DateTime end)
        {
            try
            {
                bool fetched = await Services.DailyActivityService.Instance.EnsureLoadedAsync(corpId, type, start, end);
                if (fetched) await Dispatcher.InvokeAsync(RenderPanels);
            }
            catch { }
        }

        /// <summary>每日活跃卡片：根据 item.DailyActivityView 渲染 本月热力图 / 今日 / 本周(前后5天) 视图；
        /// 数据来源由 item.DailyActivityType 决定（screen=本地屏幕使用，其他=服务端独立数据表类型）</summary>
        private UIElement BuildDailyActivityWidget(PanelItem item)
        {
            string view = string.IsNullOrEmpty(item.DailyActivityView) ? "Month" : item.DailyActivityView;
            string type = string.IsNullOrEmpty(item.DailyActivityType) ? "screen" : item.DailyActivityType;
            string? corpId = GetDailyActivityCorpId();

            // 服务端类型：确保当前视图可见范围的日期数据已缓存（未命中时异步拉取，到达后自动重绘）
            if (type != "screen")
            {
                var today = DateTime.Today;
                (DateTime start, DateTime end) = view switch
                {
                    "Today" => (today, today),
                    "Week" => (today.AddDays(-2), today),
                    _ => (new DateTime(today.Year, today.Month, 1), today)
                };
                EnsureDailyActivityLoaded(corpId, type, start, end);
            }

            UIElement content = view switch
            {
                "Today" => BuildDailyActivityToday(corpId, type),
                "Week" => BuildDailyActivityWeek(corpId, type),
                _ => BuildDailyActivityMonth(corpId, type)
            };

            // ===== 右上角下拉菜单：数据类型 + 视图切换 + 刷新 =====
            var module = CreateModuleControl(Framework.Lang.T("common.dailyActivity"), item);

            var typeMenu = new MenuItem { Header = Framework.Lang.T("common.dataType") };
            void AddTypeOption(string label, string key)
            {
                var tmi = new MenuItem { Header = label, IsCheckable = true, IsChecked = key == type };
                tmi.Click += (s, e) =>
                {
                    item.DailyActivityType = key;
                    _configManager?.Save();
                    RenderPanels();
                };
                typeMenu.Items.Add(tmi);
            }
            AddTypeOption(Framework.Lang.T("screenTime.screenUsage"), "screen");
            // 内置固定类型（番茄/屏幕时长/健身记录/鼠标键盘活跃）：始终展示，暂无数据时显示 0
            foreach (var builtIn in Services.DailyActivityTypes.BuiltIn)
                if (builtIn != type) AddTypeOption(builtIn, builtIn);
            if (type != "screen") AddTypeOption(type, type);
            // 异步加载作用域内其他类型（未登录/后端不可达时仅保留当前项）
            Dispatcher.InvokeAsync(async () =>
            {
                var types = await Services.DailyActivityService.Instance.ListTypesAsync(corpId);
                if (types == null) return;
                foreach (var t in types)
                {
                    bool exists = false;
                    foreach (MenuItem tmi in typeMenu.Items)
                        if ((tmi.Header as string) == t) { exists = true; break; }
                    if (!exists) AddTypeOption(t, t);
                }
            });
            module.AddCustomMenuItem(typeMenu);

            var viewMenu = new MenuItem { Header = Framework.Lang.T("common.view") };
            foreach (var (label, key) in DailyActivityViews)
            {
                string capturedKey = key;
                var mi = new MenuItem
                {
                    Header = label,
                    IsCheckable = true,
                    IsChecked = key == view
                };
                mi.Click += (s, e) =>
                {
                    item.DailyActivityView = capturedKey;
                    _configManager?.Save();
                    RenderPanels();
                };
                viewMenu.Items.Add(mi);
            }
            module.AddCustomMenuItem(viewMenu);

            var refreshMi = new MenuItem { Header = Framework.Lang.T("common.refresh") };
            refreshMi.Click += (s, e) =>
            {
                if (type != "screen")
                    Services.DailyActivityService.Instance.Invalidate(corpId, type);
                RenderPanels();
            };
            module.AddCustomMenuItem(refreshMi);

            module.SetContent(content);
            return module;
        }

        /// <summary>每日活跃 — 今日视图：只显示当天，大格子 + 活跃时长摘要</summary>
        private UIElement BuildDailyActivityToday(string? corpId, string type)
        {
            var today = DateTime.Today;
            double minutes = GetDailyActivityValue(corpId, type, today) ?? 0;
            int level = GetActivityLevel(minutes);
            var weekNames = Framework.Lang.T("common.weekNamesCsv").Split(',');

            var root = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };

            // 日期标题
            root.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.TF("nativePanel.sym8cc3", today, weekNames[(int)today.DayOfWeek]),
                FontSize = 12,
                Foreground = (Brush)FindResource("BrushTextMuted"),
                Margin = new Thickness(0, 0, 0, 8),
                HorizontalAlignment = HorizontalAlignment.Center
            });

            // 大格子：活跃度色块 + 时长文字
            var cell = new Border
            {
                Width = 64,
                Height = 64,
                CornerRadius = Services.ThemeTokens.Radius(8),
                Background = GetActivityLevelBrush(level),
                BorderBrush = (Brush)FindResource("BrushAccent"),
                BorderThickness = new Thickness(1.5),
                HorizontalAlignment = HorizontalAlignment.Center,
                ToolTip = minutes > 0
                    ? Framework.Lang.TF("nativePanel.active", today, FormatDailyActivityValue(type, minutes))
                    : Framework.Lang.TF("nativePanel.noActivityRecords", today)
            };
            cell.Child = new TextBlock
            {
                Text = minutes > 0
                    ? FormatDailyActivityValue(type, minutes)
                    : "—",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = level > 0 ? Brushes.White : (Brush)FindResource("BrushTextMuted"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            root.Children.Add(cell);

            // 摘要文字
            root.Children.Add(new TextBlock
            {
                Text = minutes > 0 ? Framework.Lang.TF("nativePanel.activeToday", FormatDailyActivityValue(type, minutes)) : Framework.Lang.T("nativePanel.noActivityRecordsToday"),
                FontSize = 11,
                Foreground = (Brush)FindResource("BrushTextSec"),
                Margin = new Thickness(0, 8, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            });

            return root;
        }

        /// <summary>每日活跃 — 本周视图：一行一天，显示以今天为中心前后共5天</summary>
        private UIElement BuildDailyActivityWeek(string? corpId, string type)
        {
            var today = DateTime.Today;
            var weekNames = Framework.Lang.T("common.weekNamesCsv").Split(',');
            var accent = (Brush)FindResource("BrushAccent");

            var root = new StackPanel();

            // 标题：日期范围
            var start = today.AddDays(-2);
            var end = today.AddDays(2);
            root.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.TF("nativePanel.sym8b43", start, end),
                FontSize = 12,
                Foreground = (Brush)FindResource("BrushTextMuted"),
                Margin = new Thickness(0, 0, 0, 6),
                HorizontalAlignment = HorizontalAlignment.Left
            });

            // 逐日行：日期标签 + 活跃度色条 + 时长
            for (int offset = -2; offset <= 2; offset++)
            {
                var date = today.AddDays(offset);
                bool isToday = date == today;
                bool isFuture = date > today;
                double minutes = isFuture ? 0 : (GetDailyActivityValue(corpId, type, date) ?? 0);
                int level = isFuture ? 0 : GetActivityLevel(minutes);

                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                // 日期标签
                var label = new TextBlock
                {
                    Text = isToday ? Framework.Lang.TF("nativePanel.dateToday", date) : $"{date:M/d} {weekNames[(int)date.DayOfWeek]}",
                    FontSize = FS(10),
                    Foreground = isToday ? accent : (Brush)FindResource("BrushTextMuted"),
                    FontWeight = isToday ? FontWeights.SemiBold : FontWeights.Normal,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(label, 0);
                row.Children.Add(label);

                // 活跃度色块
                var cell = new Border
                {
                    Width = 14,
                    Height = 14,
                    CornerRadius = Services.ThemeTokens.Radius(3),
                    Background = GetActivityLevelBrush(level),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 6, 0),
                    ToolTip = isFuture
                        ? Framework.Lang.TF("nativePanel.sym8c7c", date)
                        : minutes > 0
                            ? Framework.Lang.TF("nativePanel.active", date, FormatDailyActivityValue(type, minutes))
                            : Framework.Lang.TF("nativePanel.noActivityRecords", date)
                };
                if (isToday)
                {
                    cell.BorderBrush = accent;
                    cell.BorderThickness = new Thickness(1.5);
                }
                if (isFuture) cell.Opacity = 0.4;
                Grid.SetColumn(cell, 1);
                row.Children.Add(cell);

                // 时长文字
                var duration = new TextBlock
                {
                    Text = isFuture ? "" : minutes > 0
                        ? FormatDailyActivityValue(type, minutes)
                        : Framework.Lang.T("window.noRecords"),
                    FontSize = FS(10),
                    Foreground = (Brush)FindResource("BrushTextSec"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Opacity = isFuture ? 0.4 : 1
                };
                Grid.SetColumn(duration, 2);
                row.Children.Add(duration);

                root.Children.Add(row);
            }

            return root;
        }

        /// <summary>每日活跃 — 本月视图：以热力图形式展示当月每天的活跃度（每行 7 个格子 = 一周，周一起）</summary>
        private UIElement BuildDailyActivityMonth(string? corpId, string type)
        {
            const double CellMargin = 2;   // 格子四周间距
            const double MaxCell = 26;      // 格子最大边长（面板过宽时避免格子过大）

            var today = DateTime.Today;
            var first = new DateTime(today.Year, today.Month, 1);
            int daysInMonth = DateTime.DaysInMonth(today.Year, today.Month);
            // 周一起的前导空格数（DayOfWeek: 周日=0..周六=6 → 周一=0）
            int leading = ((int)first.DayOfWeek + 6) % 7;

            var root = new StackPanel();

            // 月份标题
            root.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.TF("nativePanel.sym69ad", today.Year, today.Month),
                FontSize = 12,
                Foreground = (Brush)FindResource("BrushTextMuted"),
                Margin = new Thickness(0, 0, 0, 6),
                HorizontalAlignment = HorizontalAlignment.Left
            });

            // 星期表头（一~日）——与格子同为 7 列，随宽度自适应铺满
            var weekHeader = new UniformGrid
            {
                Columns = 7,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, 3)
            };
            foreach (var wd in Framework.Lang.T("common.weekHeaderCharsCsv").Split(','))
            {
                weekHeader.Children.Add(new TextBlock
                {
                    Text = wd,
                    FontSize = FS(9),
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Foreground = (Brush)FindResource("BrushTextMuted"),
                    Opacity = 0.7
                });
            }
            root.Children.Add(weekHeader);

            // 日历格子：7 列自适应铺满可用宽度（不管卡片多宽，每行始终 7 个）
            var grid = new UniformGrid
            {
                Columns = 7,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var accent = (Brush)FindResource("BrushAccent");
            // 前导空格（占位）
            for (int i = 0; i < leading; i++)
                grid.Children.Add(new Border { Margin = new Thickness(CellMargin), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top });

            for (int day = 1; day <= daysInMonth; day++)
            {
                var date = new DateTime(today.Year, today.Month, day);
                bool isFuture = date > today;
                var cell = new Border
                {
                    Margin = new Thickness(CellMargin),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Top,
                    CornerRadius = Services.ThemeTokens.Radius(3)
                };

                if (isFuture)
                {
                    cell.Background = GetActivityLevelBrush(0);
                    cell.Opacity = 0.4;
                    cell.ToolTip = Framework.Lang.TF("nativePanel.sym8c7c", date);
                }
                else
                {
                    double minutes = GetDailyActivityValue(corpId, type, date) ?? 0;
                    int level = GetActivityLevel(minutes);
                    cell.Background = GetActivityLevelBrush(level);
                    cell.ToolTip = minutes > 0
                        ? Framework.Lang.TF("nativePanel.active", date, FormatDailyActivityValue(type, minutes))
                        : Framework.Lang.TF("nativePanel.noActivityRecords", date);
                }

                // 今天：高亮描边
                if (date == today)
                {
                    cell.BorderBrush = accent;
                    cell.BorderThickness = new Thickness(1.5);
                }

                grid.Children.Add(cell);
            }

            // 动态计算：7 列平分可用宽度，格子保持正方形（受 MaxCell 限制）
            grid.SizeChanged += (s, e) =>
            {
                double w = e.NewSize.Width;
                if (w <= 0) return;
                double inner = w / 7.0 - CellMargin * 2;
                if (inner > MaxCell) inner = MaxCell;
                if (inner < 2) inner = 2;
                foreach (var child in grid.Children)
                    if (child is Border b) { b.Width = inner; b.Height = inner; }
            };
            root.Children.Add(grid);

            return root;
        }

        // ==================== 日历卡片 ====================

        /// <summary>日历卡片：紧凑月历 + 鼠标悬停弹出放大窗口（适配微屏看不清的场景）</summary>
        private UIElement BuildCalendarWidget(PanelItem item)
        {
            var root = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var today = DateTime.Today;

            // ===== 大日期显示 =====
            // 大日子数字
            var dayText = new TextBlock
            {
                Text = today.Day.ToString(),
                FontSize = FS(42),
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource("BrushTextMain"),
                HorizontalAlignment = HorizontalAlignment.Center,
                LineHeight = 46
            };
            root.Children.Add(dayText);

            // 月份 + 星期
            var weekNames = Framework.Lang.T("common.weekNamesCsv").Split(',');
            var subText = new TextBlock
            {
                Text = Framework.Lang.TF("nativePanel.sym1613", today.Year, today.Month, weekNames[(int)today.DayOfWeek]),
                FontSize = 11,
                Foreground = (Brush)FindResource("BrushTextSec"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 2, 0, 0)
            };
            root.Children.Add(subText);

            // 活动小点行（预留：后续可绑定当日活动数据）
            var dotsPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 0)
            };
            root.Children.Add(dotsPanel);

            // 近 7 天活跃小点：颜色按活动强度分级（复用 BuildDailyActivityWidget 的数据管线）。
            // screen 类型走本地统计即时渲染；服务端类型缓存未命中时异步拉取，到达后 RenderPanels 自动重绘
            string dotType = string.IsNullOrEmpty(item.DailyActivityType) ? "screen" : item.DailyActivityType;
            string? dotCorpId = GetDailyActivityCorpId();
            if (dotType != "screen")
                EnsureDailyActivityLoaded(dotCorpId, dotType, DateTime.Today.AddDays(-6), DateTime.Today);
            for (int i = 6; i >= 0; i--)
            {
                var day = DateTime.Today.AddDays(-i);
                double? v = GetDailyActivityValue(dotCorpId, dotType, day);
                if (v is > 0) AddActivityDot(dotsPanel, GetActivityLevelBrush(GetActivityLevel(v.Value)));
            }

            // ===== 悬停弹出完整月历 =====
            var popup = new Popup
            {
                PlacementTarget = root,
                Placement = PlacementMode.MousePoint,
                AllowsTransparency = true,
                StaysOpen = true
            };
            var closeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            closeTimer.Tick += (s, e) =>
            {
                closeTimer.Stop();
                if (!root.IsMouseOver && !(popup.Child != null && popup.Child.IsMouseOver))
                    popup.IsOpen = false;
            };

            root.MouseEnter += (s, e) => { closeTimer.Stop(); popup.IsOpen = true; };
            root.MouseLeave += (s, e) => closeTimer.Start();
            popup.AddHandler(UIElement.MouseEnterEvent, new MouseEventHandler((s, e) => closeTimer.Stop()), true);
            popup.AddHandler(UIElement.MouseLeaveEvent, new MouseEventHandler((s, e) => closeTimer.Start()), true);

            popup.Child = BuildCalendarPopupContent(today, today);

            return WrapWidget(Framework.Lang.T("nativePanel.calendar"), root, item);
        }

        /// <summary>添加活动小点（日历卡片用）</summary>
        private void AddActivityDot(StackPanel panel, string brushKey)
            => AddActivityDot(panel, (Brush)FindResource(brushKey));

        /// <summary>小点重载：直接以 Brush 填充（活跃等级颜色是即时构造的 SolidColorBrush，无资源键）</summary>
        private void AddActivityDot(StackPanel panel, Brush brush)
        {
            panel.Children.Add(new Ellipse
            {
                Width = 5,
                Height = 5,
                Fill = brush,
                Margin = new Thickness(2, 0, 2, 0)
            });
        }

        /// <summary>日历导航按钮（‹ / ›）</summary>
        private Button MakeCalendarNavButton(string content)
        {
            return new Button
            {
                Content = content,
                Width = 20,
                Height = 20,
                FontSize = 13,
                Padding = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = (Brush)FindResource("BrushTextSec"),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        /// <summary>日历星期表头（Sun~Sat，周日起）</summary>
        private UniformGrid BuildCalendarWeekHeader(double fontSize, double bottomMargin)
        {
            var weekHeader = new UniformGrid
            {
                Columns = 7,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, bottomMargin)
            };
            foreach (var wd in new[] { "Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat" })
            {
                weekHeader.Children.Add(new TextBlock
                {
                    Text = wd,
                    FontSize = fontSize,
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Foreground = (Brush)FindResource("BrushTextMuted")
                });
            }
            return weekHeader;
        }

        /// <summary>构建日历网格：日期卡片（数字），今天高亮描边</summary>
        private void BuildCalendarGrid(UniformGrid grid, DateTime month, DateTime today,
            double dayFontSize, double radius, double pad, bool interactive)
        {
            var first = new DateTime(month.Year, month.Month, 1);
            int daysInMonth = DateTime.DaysInMonth(month.Year, month.Month);
            int leading = (int)first.DayOfWeek; // 周日起：前导空格数

            var cellBG = (Brush)FindResource("BrushInputBG");
            var accent = (Brush)FindResource("BrushAccent");
            var textMain = (Brush)FindResource("BrushTextMain");

            for (int i = 0; i < leading; i++)
                grid.Children.Add(new Border { Margin = new Thickness(1.5) });

            for (int day = 1; day <= daysInMonth; day++)
            {
                var date = new DateTime(month.Year, month.Month, day);
                bool isToday = date == today;

                var cell = new Border
                {
                    Background = cellBG,
                    CornerRadius = new CornerRadius(radius),
                    Margin = new Thickness(1.5),
                    Padding = new Thickness(pad),
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                if (isToday)
                {
                    cell.BorderBrush = accent;
                    cell.BorderThickness = new Thickness(1.5);
                }

                var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                stack.Children.Add(new TextBlock
                {
                    Text = day.ToString(),
                    FontSize = dayFontSize,
                    FontWeight = isToday ? FontWeights.Bold : FontWeights.Normal,
                    Foreground = textMain,
                    HorizontalAlignment = HorizontalAlignment.Center
                });
                cell.Child = stack;

                if (interactive)
                {
                    var hoverBG = (Brush)FindResource("BrushListViewItemMouseOver");
                    cell.MouseEnter += (s, e) => cell.Background = hoverBG;
                    cell.MouseLeave += (s, e) => cell.Background = cellBG;
                }

                grid.Children.Add(cell);
            }
        }

        /// <summary>构建日历悬停放大弹窗内容（大尺寸月历，便于微屏下查看）</summary>
        private UIElement BuildCalendarPopupContent(DateTime month, DateTime today)
        {
            var popupRoot = new Border
            {
                Background = (Brush)FindResource("BrushDialogBG"),
                BorderBrush = (Brush)FindResource("BrushBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = Services.ThemeTokens.Radius(8),
                Padding = new Thickness(14),
                Margin = new Thickness(10), // 为阴影留出空间
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 20,
                    ShadowDepth = 4,
                    Opacity = 0.5,
                    Color = Colors.Black
                }
            };

            var stack = new StackPanel { Width = 380 };

            // 月份标题
            stack.Children.Add(new TextBlock
            {
                Text = $"{month.Year}/{month.Month:D2}",
                FontSize = FS(16),
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource("BrushTextMain"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 8)
            });

            // 星期表头
            stack.Children.Add(BuildCalendarWeekHeader(12, 4));

            // 大尺寸日期网格
            var bigGrid = new UniformGrid { Columns = 7 };
            BuildCalendarGrid(bigGrid, month, today, dayFontSize: 15, radius: 6, pad: 4, interactive: true);
            stack.Children.Add(bigGrid);

            popupRoot.Child = stack;
            return popupRoot;
        }

        // ==================== 插件卡片 ====================

        /// <summary>构建外部插件卡片 UI</summary>
        private UIElement BuildPluginWidget(PanelItem item)
        {
            var pluginId = item.PluginId;
            if (string.IsNullOrEmpty(pluginId))
            {
                return WrapWidget(Framework.Lang.T("common.pluginsEmoji"), new TextBlock
                {
                    Text = Framework.Lang.T("nativePanel.noPluginSpecified"),
                    Foreground = (Brush)FindResource("BrushTextMuted"),
                    Opacity = 0.6,
                    Margin = new Thickness(8)
                }, item);
            }

            var loader = PluginLoaderService.Instance;
            var plugin = loader.GetPlugin(pluginId);
            if (plugin == null)
            {
                return WrapWidget(Framework.Lang.T("common.pluginsEmoji"), new TextBlock
                {
                    Text = Framework.Lang.TF("market.pluginNotLoaded", pluginId),
                    Foreground = (Brush)FindResource("BrushTextMuted"),
                    Opacity = 0.6,
                    Margin = new Thickness(8)
                }, item);
            }

            var ui = loader.CreatePluginUI(pluginId);
            if (ui == null)
            {
                return WrapWidget($"{plugin.Config.Icon} {plugin.Config.DisplayName}", new TextBlock
                {
                    Text = Framework.Lang.T("market.createPluginUiFailed"),
                    Foreground = (Brush)FindResource("BrushTextMuted"),
                    Opacity = 0.6,
                    Margin = new Thickness(8)
                }, item);
            }

            var title = string.IsNullOrEmpty(item.Title)
                ? $"{plugin.Config.Icon} {plugin.Config.DisplayName}"
                : item.Title;

            return WrapWidget(title, ui, item);
        }

        #endregion

        #region 好友面板

        /// <summary>好友在线状态 → 颜色</summary>
        private Brush GetFriendStatusBrush(string? status) => status switch
        {
            "online" => new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x50)), // 绿色 在线
            "away"   => new SolidColorBrush(Color.FromRgb(0xFF, 0xB3, 0x00)), // 橙黄 离开
            "busy"   => new SolidColorBrush(Color.FromRgb(0xF4, 0x43, 0x36)), // 红色 忙碌
            _        => new SolidColorBrush(Color.FromRgb(0x9E, 0x9E, 0x9E)), // 灰色 离线
        };

        /// <summary>好友在线状态 → 中文标签</summary>
        private string GetFriendStatusLabel(string? status) => status switch
        {
            "online" => Framework.Lang.T("common.online"),
            "away"   => Framework.Lang.T("common.away"),
            "busy"   => Framework.Lang.T("digitalEmployee.busy"),
            _        => Framework.Lang.T("common.offline"),
        };

        /// <summary>后端好友列表缓存（供好友卡片展示与选择器使用）</summary>
        private List<FriendUser>? _friendListCache;

        /// <summary>若缓存为空则异步加载后端好友列表，完成后刷新面板</summary>
        private void TriggerFriendListLoad()
        {
            if (_friendListCache != null) return;
            var app = (App)Application.Current;
            if (string.IsNullOrEmpty(app.AppSettings.AccountToken)) return; // 未登录不请求
            _ = LoadFriendListAsync();
        }

        private async Task LoadFriendListAsync()
        {
            try
            {
                var list = await FriendService.Instance.GetFriendListAsync();
                if (list == null) return;
                _friendListCache = list;
                await Dispatcher.InvokeAsync(() => RenderPanels());
            }
            catch { /* 忽略加载失败，面板保持占位提示 */ }
        }

        /// <summary>异步加载好友头像（URL 下载 / base64 解码），成功后替换首字占位；失败保留占位</summary>
        private async void ApplyFriendAvatarAsync(Border border, string? avatar)
        {
            if (string.IsNullOrWhiteSpace(avatar)) return;
            try
            {
                byte[] bytes;
                if (avatar.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                    bytes = await http.GetByteArrayAsync(avatar);
                }
                else
                {
                    bytes = Convert.FromBase64String(avatar);
                }
                if (bytes.Length == 0) return;

                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.StreamSource = new System.IO.MemoryStream(bytes);
                bmp.EndInit();
                bmp.Freeze();

                border.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
                border.Child = null;
            }
            catch { /* 加载失败：保留首字占位头像 */ }
        }

        /// <summary>好友资料变更（后端 WS 推送 friend_profile_updated）：
        /// 同步更新缓存中对应好友的昵称与头像并重绘面板；缓存未建立时不处理（下次加载会取到最新数据），
        /// 缓存中找不到该用户（如加密格式升级/新好友）则重拉全量列表兜底</summary>
        public void UpdateFriendProfile(string userId, string? nickName, string? avatar)
        {
            var cache = _friendListCache;
            if (cache == null) return;
            var f = cache.FirstOrDefault(x => x.UserId == userId);
            if (f == null)
            {
                _ = LoadFriendListAsync();
                return;
            }
            if (nickName != null) f.NickName = nickName;
            if (avatar != null) f.Avatar = avatar;
            RenderPanels();
        }

        /// <summary>好友上/下线（后端 WS 推送 friend_online/friend_offline）：
        /// 按 encrypt2 确定性密文匹配缓存好友项并更新在线状态，重绘面板；缓存未建立时不处理</summary>
        public void UpdateFriendOnlineStatus(string userId, bool online)
        {
            var cache = _friendListCache;
            if (cache == null) return;
            var f = cache.FirstOrDefault(x => x.UserId == userId);
            if (f == null) return;
            f.IsOnline = online ? 1 : 0;
            RenderPanels();
        }

        private UIElement BuildFriendWidget(PanelItem item)
        {
            item.FriendUserIds ??= new List<string>();

            // 列表展示已勾选的后端好友；未选择时显示“圆加号”引导占位（点击选择好友）
            UIElement content = BuildFriendListContent(item);

            // 基于 ModuleControl 基础组件包装（直接添加菜单项，保留子菜单）
            var module = CreateModuleControl(Framework.Lang.T("common.friends"), item);

            // 选择好友（从后端好友列表勾选展示，可多选）
            var selectMi = new MenuItem { Header = Framework.Lang.T("nativePanel.selectFriends") };
            selectMi.Click += (s, e) => ShowFriendPickerDialog(item);
            module.AddCustomMenuItem(selectMi);

            // 添加新好友
            var addMi = new MenuItem { Header = Framework.Lang.T("nativePanel.addNewFriend") };
            addMi.Click += (s, e) => ShowAddFriendByCodeDialog();
            module.AddCustomMenuItem(addMi);

            module.SetContent(content);
            return module;
        }

        /// <summary>好友列表内容：按 FriendUserIds 顺序渲染已勾选的后端好友；未选择时显示圆加号占位</summary>
        private UIElement BuildFriendListContent(PanelItem item)
        {
            TriggerFriendListLoad(); // 缓存为空时触发异步加载

            var container = new StackPanel();
            var cache = _friendListCache;

            // 按卡片指定的 userId 顺序取出存在的好友（缓存未就绪时视为空）
            var shown = cache == null
                ? new List<FriendUser>()
                : item.FriendUserIds!
                    .Select(id => cache.FirstOrDefault(f => f.UserId == id))
                    .Where(f => f != null)
                    .Cast<FriendUser>()
                    .ToList();

            // 未选择好友 → 圆加号占位（点击打开好友选择器）
            if (shown.Count == 0)
            {
                container.Children.Add(BuildFriendEmptyPlaceholder(item));
                return container;
            }

            foreach (var f in shown)
                container.Children.Add(BuildFriendListRow(f));

            return container;
        }

        /// <summary>未选择好友时的占位：圆加号，点击打开好友选择器</summary>
        private UIElement BuildFriendEmptyPlaceholder(PanelItem item)
        {
            double size = 46;
            var circle = new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(size / 2),
                BorderBrush = (Brush)FindResource("BrushTextMuted"),
                BorderThickness = new Thickness(1.5),
                Background = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                ToolTip = Framework.Lang.T("nativePanel.clickToSelectFriends"),
                Margin = new Thickness(0, 8, 0, 8)
            };
            circle.Child = new TextBlock
            {
                Text = "+",
                FontSize = FS(28),
                FontWeight = FontWeights.Light,
                Foreground = (Brush)FindResource("BrushTextMuted"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            circle.MouseLeftButtonUp += (s, e) => { if (!_isEditMode) ShowFriendPickerDialog(item); };
            return circle;
        }

        /// <summary>好友列表中的单行：头像（带在线状态点）+ 昵称 + 状态</summary>
        private UIElement BuildFriendListRow(FriendUser f)
        {
            string status = f.IsOnline == 1 ? "online" : "offline";

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 4, 0, 4),
                Cursor = Cursors.Hand,
                ToolTip = Framework.Lang.T("nativePanel.friendDisplayHint")
            };

            // 圆形头像 + 右下角在线状态点
            double size = 30;
            var avatarGrid = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
            var avatarBorder = new Border
            {
                Width = size, Height = size,
                CornerRadius = new CornerRadius(size / 2),
                Background = (Brush)FindResource("BrushAccent")
            };
            string fallback = !string.IsNullOrWhiteSpace(f.NickName) ? f.NickName.Substring(0, 1) : "\U0001F642";
            avatarBorder.Child = new Emoji.Wpf.TextBlock
            {
                Text = fallback,
                Foreground = Brushes.White,
                FontSize = size * 0.42,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            // 异步加载真实头像（URL 下载 / base64 解码），成功后替换首字占位
            ApplyFriendAvatarAsync(avatarBorder, f.Avatar);
            avatarGrid.Children.Add(avatarBorder);
            double dotSize = Math.Max(10, size * 0.28);
            avatarGrid.Children.Add(new Border
            {
                Width = dotSize, Height = dotSize,
                CornerRadius = new CornerRadius(dotSize / 2),
                Background = GetFriendStatusBrush(status),
                BorderBrush = (Brush)FindResource("BrushInputBG"),
                BorderThickness = new Thickness(2),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                ToolTip = GetFriendStatusLabel(status)
            });
            row.Children.Add(avatarGrid);

            // 昵称 + 在线状态
            var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            col.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = string.IsNullOrWhiteSpace(f.NickName) ? f.UserName : f.NickName,
                FontSize = FS(14),
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("BrushTextMain"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 170
            });
            col.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = GetFriendStatusLabel(status),
                FontSize = 11,
                Foreground = (Brush)FindResource("BrushTextMuted"),
                Margin = new Thickness(0, 2, 0, 0)
            });
            row.Children.Add(col);

            return row;
        }

        /// <summary>选择好友弹窗：列出全部后端好友并勾选，勾选者将在卡片列表中展示</summary>
        private async void ShowFriendPickerDialog(PanelItem item)
        {
            if (_configManager == null) return;
            item.FriendUserIds ??= new List<string>();

            var app = (App)Application.Current;
            if (string.IsNullOrEmpty(app.AppSettings.AccountToken))
            {
                ThemedMessageBox.Show(Window.GetWindow(this), Framework.Lang.T("nativePanel.loginRequiredSelectFriends"), Framework.Lang.T("common.notice"));
                return;
            }

            // 拉取最新好友列表
            var friends = await FriendService.Instance.GetFriendListAsync();
            if (friends == null)
            {
                ThemedMessageBox.Show(Window.GetWindow(this), Framework.Lang.T("nativePanel.fetchFriendsFailed"), Framework.Lang.T("common.notice"));
                return;
            }
            _friendListCache = friends; // 顺便更新缓存

            var dialog = new Window
            {
                Title = Framework.Lang.T("nativePanel.selectFriends"),
                Width = 360,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = Window.GetWindow(this),
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Background = (Brush)FindResource("BrushDialogBG"),
                Foreground = (Brush)FindResource("BrushTextMain")
            };
            dialog.SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(dialog);

            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("nativePanel.checkTheFriendsTo"),
                Foreground = (Brush)FindResource("BrushTextMuted"),
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 12)
            });

            var listPanel = new StackPanel();
            var checks = new List<(FriendUser f, CheckBox cb)>();

            if (friends.Count == 0)
            {
                listPanel.Children.Add(new Emoji.Wpf.TextBlock
                {
                    Text = Framework.Lang.T("nativePanel.noFriendsYetPlease"),
                    Foreground = (Brush)FindResource("BrushTextMuted"),
                    FontSize = FS(12),
                });
            }
            else
            {
                foreach (var f in friends)
                {
                    var cb = new CheckBox
                    {
                        IsChecked = item.FriendUserIds.Contains(f.UserId),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 10, 0)
                    };
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 5) };
                    row.Children.Add(cb);

                    // 头像圆
                    var avatar = new Border
                    {
                        Width = 28, Height = 28,
                        CornerRadius = new CornerRadius(14),
                        Background = (Brush)FindResource("BrushAccent"),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    string fb = !string.IsNullOrWhiteSpace(f.NickName) ? f.NickName.Substring(0, 1) : "\U0001F642";
                    avatar.Child = new Emoji.Wpf.TextBlock
                    {
                        Text = fb,
                        Foreground = Brushes.White,
                        FontSize = 12,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    row.Children.Add(avatar);

                    // 昵称 + 在线状态
                    var nameCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
                    nameCol.Children.Add(new Emoji.Wpf.TextBlock
                    {
                        Text = string.IsNullOrWhiteSpace(f.NickName) ? f.UserName : f.NickName,
                        Foreground = (Brush)FindResource("BrushTextMain"),
                        FontSize = FS(13),
                    });
                    nameCol.Children.Add(new Emoji.Wpf.TextBlock
                    {
                        Text = f.IsOnline == 1 ? Framework.Lang.T("common.online") : Framework.Lang.T("common.offline"),
                        Foreground = (Brush)FindResource("BrushTextMuted"),
                        FontSize = FS(10),
                        Margin = new Thickness(0, 1, 0, 0)
                    });
                    row.Children.Add(nameCol);

                    listPanel.Children.Add(row);
                    checks.Add((f, cb));
                }
            }

            // 好友较多时可滚动
            root.Children.Add(new ScrollViewer
            {
                Content = listPanel,
                MaxHeight = 320,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            });

            var btnPanel = new DockPanel { Margin = new Thickness(0, 16, 0, 0), LastChildFill = false };
            var okBtn = new Button { Content = Framework.Lang.T("common.ok"), Width = 70, Margin = new Thickness(0, 0, 10, 0), Style = (Style)FindResource("PrimaryButtonStyle") };
            var cancelBtn = new Button { Content = Framework.Lang.T("common.cancel"), Width = 70, Style = (Style)FindResource("StandardButtonStyle") };
            bool goAddFriend = false;
            var addBtn = new Button { Content = Framework.Lang.T("nativePanel.addFriend"), Padding = new Thickness(10, 4, 10, 4), Style = (Style)FindResource("StandardButtonStyle") };
            addBtn.Click += (s, e) => { goAddFriend = true; dialog.DialogResult = false; };
            okBtn.Click += (s, e) =>
            {
                item.FriendUserIds = checks.Where(c => c.cb.IsChecked == true).Select(c => c.f.UserId).ToList();
                _configManager?.Save();
                RenderPanels();
                dialog.DialogResult = true;
            };
            cancelBtn.Click += (s, e) => dialog.DialogResult = false;
            DockPanel.SetDock(addBtn, Dock.Left);
            DockPanel.SetDock(cancelBtn, Dock.Right);
            DockPanel.SetDock(okBtn, Dock.Right);
            btnPanel.Children.Add(addBtn);
            btnPanel.Children.Add(cancelBtn);
            btnPanel.Children.Add(okBtn);
            root.Children.Add(btnPanel);

            dialog.Content = root;
            dialog.ShowDialog();

            // 关闭后跳转设置页好友管理（搜索/添加好友），添加完成后可再次打开本弹窗勾选
            if (goAddFriend)
                ((App)Application.Current).OpenSettings(sw => sw.SwitchToFriendsPage());
        }

        private void AddFriendPanel_Click(object sender, RoutedEventArgs e)
        {
            if (_currentWindowConfig == null || _configManager == null) return;
            var newPanel = new PanelItem
            {
                Type = PanelType.Friend,
                Title = Framework.Lang.T("common.friends")
            };
            AddTopLevelPanel(newPanel);
        }

        /// <summary>通过邀请码添加新好友（暂无后端，先根据邀请码创建一个新的好友卡片）</summary>
        private void ShowAddFriendByCodeDialog()
        {
            if (_currentWindowConfig == null || _configManager == null) return;

            var dialog = new Window
            {
                Title = Framework.Lang.T("nativePanel.addNewFriend"),
                Width = 340,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Background = (Brush)FindResource("BrushDialogBG"),
                Foreground = (Brush)FindResource("BrushTextMain"),
                Owner = Window.GetWindow(this)
            };
            dialog.SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(dialog);

            var root = new StackPanel { Margin = new Thickness(16) };
            root.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("nativePanel.enterAFriendInvite"),
                Foreground = (Brush)FindResource("BrushTextMain"),
                Margin = new Thickness(0, 0, 0, 8)
            });
            var codeBox = new TextBox { Style = (Style)Application.Current.FindResource("GlobalTextBoxStyle") };
            root.Children.Add(codeBox);
            root.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("nativePanel.enterTheOtherParty"),
                Foreground = (Brush)FindResource("BrushTextMuted"),
                FontSize = 11,
                Margin = new Thickness(0, 6, 0, 16)
            });

            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var okBtn = new Button { Content = Framework.Lang.T("common.add"), Width = 70, Margin = new Thickness(0, 0, 10, 0), Style = (Style)Application.Current.FindResource("PrimaryButtonStyle") };
            var cancelBtn = new Button { Content = Framework.Lang.T("common.cancel"), Width = 70, Style = (Style)Application.Current.FindResource("StandardButtonStyle") };
            okBtn.Click += (s, e) =>
            {
                var code = codeBox.Text.Trim();
                if (string.IsNullOrEmpty(code))
                {
                    MessageBox.Show(Framework.Lang.T("nativePanel.pleaseEnterTheInvite"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                var newPanel = new PanelItem
                {
                    Type = PanelType.Friend,
                    Title = Framework.Lang.T("common.friends"),
                    FriendName = Framework.Lang.T("settings.friendsPadded") + code,
                    FriendEmoji = "\U0001F642",
                    FriendStatusText = Framework.Lang.T("common.online"),
                    FriendOnlineStatus = "online"
                };
                AddTopLevelPanel(newPanel);
                dialog.DialogResult = true;
            };
            cancelBtn.Click += (s, e) => dialog.DialogResult = false;
            btnPanel.Children.Add(okBtn);
            btnPanel.Children.Add(cancelBtn);
            root.Children.Add(btnPanel);

            dialog.Content = root;
            dialog.ShowDialog();
        }

        #endregion

        #region 剪贴板收藏（已移除自动监听）
        #endregion

        #region 键盘/鼠标计数器 UI（仅底部状态栏展示，不进系统信息卡片）

        /// <summary>底部状态栏统计的完整信息 Tooltip：窄侧边栏下数字可能被截断看不全，悬停显示带千分位的精确值</summary>
        private static string FormatKeyCountTooltip(int count)
            => $"{Framework.Lang.T("nativePanel.todayKeystrokes")}: {count:N0}";

        private static string FormatMouseDistanceTooltip(long pixels)
            => $"{Framework.Lang.T("nativePanel.mouseMovement")}: {pixels:N0} px";

        private void OnKeyCountChanged(int count)
        {
            Dispatcher.BeginInvoke(() =>
            {
                keyCountText.Text = $"⌨ {KeyboardHookService.FormatCount(count)}";
                keyCountText.ToolTip = FormatKeyCountTooltip(count);
            });
        }

        private void OnMouseDistanceChanged(long distance)
        {
            // 降低更新频率（每100次调用更新一次 UI）
            if (distance % 100 != 0) return;
            Dispatcher.BeginInvoke(() =>
            {
                mouseDistText.Text = $"🖱 {MouseHookService.FormatDistance(distance)}";
                mouseDistText.ToolTip = FormatMouseDistanceTooltip(distance);
            });
        }

        /// <summary>通用系统指标行：圆角浅色卡片（弃用 Accent 实底蓝），左侧 Emoji.Wpf 彩色图标 + 右侧加粗数值。</summary>
        private Border CreateMetricCard(string icon, string value, string toolTip)
        {
            var valueText = new TextBlock
            {
                Text = value,
                FontSize = FS(12),
                FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            valueText.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMain");
            var iconText = new Emoji.Wpf.TextBlock
            {
                Text = icon,
                FontSize = FS(13),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var row = new DockPanel();
            DockPanel.SetDock(iconText, Dock.Left);
            row.Children.Add(iconText);
            row.Children.Add(valueText);

            var card = new Border
            {
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(4, 2, 4, 2),
                ToolTip = toolTip,
                Child = row,
                Tag = valueText // 指标刷新时只更新数值文本，图标保持不变
            };
            // 样式键走 SetResourceReference（门禁：禁 FindResource 字面量），且随主题切换自动换色
            card.SetResourceReference(Border.BackgroundProperty, "BrushInputBG");
            card.SetResourceReference(Border.BorderBrushProperty, "BrushBorder");
            card.SetResourceReference(Border.CornerRadiusProperty, "CornerRadiusMedium");
            return card;
        }

        private static string FormatMemGB(ulong bytes) => $"{bytes / 1073741824.0:0.0} GB";

        /// <summary>字节/秒 速率格式化：不足 1KB 显示 0K，KB 级取整，MB 级一位小数。</summary>
        private static string FormatNetRate(double bytesPerSec)
        {
            if (bytesPerSec < 1024) return "0K";
            if (bytesPerSec < 1048576) return $"{bytesPerSec / 1024:0}K";
            return $"{bytesPerSec / 1048576:0.0}M";
        }

        /// <summary>总流量格式化：无 /s 后缀（与速率区分），K/M 取整、G 级一位小数。</summary>
        private static string FormatNetTotal(double bytes)
        {
            if (bytes < 1048576) return $"{bytes / 1024:0}K";
            if (bytes < 1073741824) return $"{bytes / 1048576:0.0}M";
            return $"{bytes / 1073741824:0.0}G";
        }

        // CPU / 内存 / 网络三块的图标、数值与 ToolTip（图标交 Emoji.Wpf 彩色渲染，数值单独刷新；无翻译词）
        private const string CpuIcon = "🖥";
        private const string MemIcon = "🧠";
        private const string NetIcon = "🌐";
        private static string CpuValue(SystemMetrics? m) => m == null || m.CpuPercent < 0 ? "--" : $"{m.CpuPercent:0}%";
        private static string CpuTip(SystemMetrics? m) => m == null || m.CpuPercent < 0 ? "CPU --" : $"CPU {m.CpuPercent:0}%";
        private static string MemValue(SystemMetrics? m) => m == null || m.MemoryTotalBytes == 0 ? "--" : $"{m.MemoryPercent}%";
        private static string MemTip(SystemMetrics? m) => m == null || m.MemoryTotalBytes == 0 ? "RAM --"
            : $"{FormatMemGB(m.MemoryUsedBytes)} / {FormatMemGB(m.MemoryTotalBytes)} ({m.MemoryPercent}%)";
        private static string NetValue(SystemMetrics? m, bool total) => m == null ? "--"
            : total ? FormatNetTotal(m.NetTotalDownBytes + m.NetTotalUpBytes)
                    : $"{FormatNetRate(m.NetDownBytesPerSec + m.NetUpBytesPerSec)}/s";
        private static string NetTip(SystemMetrics? m, bool total) => m == null ? "NET --"
            : total ? $"Σ ↓ {FormatNetTotal(m.NetTotalDownBytes)}  ↑ {FormatNetTotal(m.NetTotalUpBytes)}"
                    : $"↓ {FormatNetRate(m.NetDownBytesPerSec)}/s  ↑ {FormatNetRate(m.NetUpBytesPerSec)}/s";

        private void CreateCpuPanel(StackPanel container)
        {
            var m = SystemMetricsService.Instance.Last;
            _cpuCard = CreateMetricCard(CpuIcon, CpuValue(m), CpuTip(m));
            container.Children.Add(_cpuCard);
        }

        private void CreateMemoryPanel(StackPanel container)
        {
            var m = SystemMetricsService.Instance.Last;
            _memoryCard = CreateMetricCard(MemIcon, MemValue(m), MemTip(m));
            container.Children.Add(_memoryCard);
        }

        private void CreateNetworkPanel(StackPanel container)
        {
            var m = SystemMetricsService.Instance.Last;
            _netCard = CreateMetricCard(NetIcon, NetValue(m, _netShowTotal), NetTip(m, _netShowTotal));
            // 点击在 实时速率 / 今日累计总流量 间切换（手型光标提示可点）
            _netCard.Cursor = Cursors.Hand;
            _netCard.MouseLeftButtonDown += (s, e) =>
            {
                _netShowTotal = !_netShowTotal;
                RefreshNetCard();
            };
            container.Children.Add(_netCard);
        }

        /// <summary>按当前显示模式立即刷新网络卡数值与 ToolTip（点击切换时用）。</summary>
        private void RefreshNetCard()
        {
            if (_netCard == null) return;
            var m = SystemMetricsService.Instance.Last;
            ((TextBlock)_netCard.Tag).Text = NetValue(m, _netShowTotal);
            _netCard.ToolTip = NetTip(m, _netShowTotal);
        }

        /// <summary>系统指标更新回调（后台线程触发）：切回 UI 线程刷新 CPU/内存/网络三块；无对应卡片（引用为空）时跳过。</summary>
        private void OnSystemMetricsChanged(SystemMetrics m)
        {
            if (_cpuCard == null && _memoryCard == null && _netCard == null) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_cpuCard != null) { ((TextBlock)_cpuCard.Tag).Text = CpuValue(m); _cpuCard.ToolTip = CpuTip(m); }
                if (_memoryCard != null) { ((TextBlock)_memoryCard.Tag).Text = MemValue(m); _memoryCard.ToolTip = MemTip(m); }
                if (_netCard != null) { ((TextBlock)_netCard.Tag).Text = NetValue(m, _netShowTotal); _netCard.ToolTip = NetTip(m, _netShowTotal); }
            });
        }

        #endregion

        #region 便签

        private StickyNotePanel? _stickyNotePanelDialog;

        private void RefreshStickyNotesInto(StackPanel container)
        {
            container.Children.Clear();
            var notes = StickyNoteManager.GetAll();
            foreach (var note in notes)
            {
                container.Children.Add(BuildStickyNoteItem(note, container));
            }
            if (notes.Count == 0)
            {
                container.Children.Add(new Emoji.Wpf.TextBlock
                {
                    Text = Framework.Lang.T("nativePanel.noStickyNotes"),
                    Foreground = (Brush)FindResource("BrushTextMuted"),
                    FontSize = 11,
                    Margin = new Thickness(4)
                });
            }
        }

        /// <summary>渲染面板级便签（per-panel 存储）；onEmptyAdd 非空时空列表提示可点击直接添加</summary>
        private void RefreshPanelStickyNotes(StackPanel container, PanelItem item, Action? onEmptyAdd = null)
        {
            container.Children.Clear();
            var notes = item.StickyNotes ?? new List<StickyNote>();
            foreach (var note in notes.OrderByDescending(n => n.UpdatedAt))
            {
                container.Children.Add(BuildPanelStickyNoteItem(note, container, item));
            }
            if (notes.Count == 0)
            {
                container.Children.Add(onEmptyAdd != null
                    ? BuildEmptyAddTip(Framework.Lang.T("nativePanel.noStickyNotesClick"), onEmptyAdd)
                    : new Emoji.Wpf.TextBlock
                    {
                        Text = Framework.Lang.T("nativePanel.noStickyNotes"),
                        Foreground = (Brush)FindResource("BrushTextMuted"),
                        FontSize = 11,
                        Margin = new Thickness(4)
                    });
            }
        }

        private UIElement BuildPanelStickyNoteItem(StickyNote note, StackPanel container, PanelItem item)
        {
            var row = new DockPanel
            {
                Margin = new Thickness(2, 1, 2, 1),
                Cursor = Cursors.Hand,
                Height = 22
            };

            // 右键菜单：删除便签（无需进入编辑模式）
            var noteMenu = new ContextMenu();
            var deleteNoteItem = new MenuItem { Header = Framework.Lang.T("common.deleteStickyNote") };
            deleteNoteItem.Click += (s, e) =>
            {
                item.StickyNotes?.RemoveAll(n => n.Id == note.Id);
                _configManager?.Save();
                RefreshPanelStickyNotes(container, item);
            };
            noteMenu.Items.Add(deleteNoteItem);
            var noteHideMi = new MenuItem { Header = Framework.Lang.T("common.hideModuleFrame"), IsCheckable = true, IsChecked = item.HideFrame };
            noteHideMi.Click += (s, e) => { item.HideFrame = noteHideMi.IsChecked; _configManager?.Save(); RenderPanels(); };
            noteMenu.Items.Add(noteHideMi);
            row.ContextMenu = noteMenu;

            var delBtn = new Button
            {
                Content = "✕", Width = 18, Height = 18,
                Background = Brushes.Transparent,
                Foreground = (Brush)FindResource("BrushTextMuted"),
                BorderThickness = new Thickness(0), FontSize = FS(10),
                Padding = new Thickness(0), Cursor = Cursors.Hand,
                ToolTip = Framework.Lang.T("common.delete"), Visibility = Visibility.Collapsed
            };
            DockPanel.SetDock(delBtn, Dock.Right);
            row.Children.Add(delBtn);

            if (_isEditMode)
            {
                row.MouseEnter += (s, e) => delBtn.Visibility = Visibility.Visible;
                row.MouseLeave += (s, e) => delBtn.Visibility = Visibility.Collapsed;
            }

            var textBlock = new Emoji.Wpf.TextBlock
            {
                Text = note.Preview, FontSize = 11,
                Foreground = (Brush)FindResource("BrushTextMain"), VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = note.Content?.Length > 200 ? note.Content.Substring(0, 200) + "..." : note.Content
            };
            row.Children.Add(textBlock);

            row.MouseLeftButtonUp += (s, e) =>
            {
                if (e.Handled) return;
                OpenPanelStickyNoteEditor(note, container, item);
            };

            delBtn.Click += (s, e) =>
            {
                item.StickyNotes?.RemoveAll(n => n.Id == note.Id);
                _configManager?.Save();
                RefreshPanelStickyNotes(container, item);
                e.Handled = true;
            };

            return row;
        }

        private void OpenPanelStickyNoteEditor(StickyNote note, StackPanel container, PanelItem item, Action<StickyNote>? onCommitNew = null)
        {
            if (_stickyNotePanelDialog == null)
                _stickyNotePanelDialog = new StickyNotePanel();

            if (_mainWindow != null)
            {
                // 便签浮窗贴着本侧边栏弹出（左停靠弹右侧、右停靠弹左侧），弹窗宽度 420
                double noteLeft = _mainWindow.GetFlyoutLeft(420);

                _stickyNotePanelDialog.Show(_mainWindow,
                    noteLeft,
                    _mainWindow.Top, 300, _mainWindow.Height,
                    note, () =>
                    {
                        note.UpdatedAt = DateTime.Now;
                        _configManager?.Save();
                        RefreshPanelStickyNotes(container, item);
                    },
                    onCommitNew);
            }
        }

        private UIElement BuildStickyNoteItem(StickyNote note, StackPanel container)
        {
            var row = new DockPanel
            {
                Margin = new Thickness(2, 1, 2, 1),
                Cursor = Cursors.Hand,
                Height = 22
            };

            // 删除按钮
            var delBtn = new Button
            {
                Content = "✕", Width = 18, Height = 18,
                Background = Brushes.Transparent,
                Foreground = (Brush)FindResource("BrushTextMuted"),
                BorderThickness = new Thickness(0), FontSize = FS(10),
                Padding = new Thickness(0), Cursor = Cursors.Hand,
                ToolTip = Framework.Lang.T("common.delete"), Visibility = Visibility.Collapsed
            };
            DockPanel.SetDock(delBtn, Dock.Right);
            row.Children.Add(delBtn);

            if (_isEditMode)
            {
                row.MouseEnter += (s, e) => delBtn.Visibility = Visibility.Visible;
                row.MouseLeave += (s, e) => delBtn.Visibility = Visibility.Collapsed;
            }

            var textBlock = new Emoji.Wpf.TextBlock
            {
                Text = note.Preview, FontSize = 11,
                Foreground = (Brush)FindResource("BrushTextMain"), VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = note.Content?.Length > 200 ? note.Content.Substring(0, 200) + "..." : note.Content
            };
            row.Children.Add(textBlock);

            // 点击打开编辑
            string noteId = note.Id;
            row.MouseLeftButtonUp += (s, e) =>
            {
                if (e.Handled) return;
                OpenStickyNoteEditor(noteId, container);
            };

            delBtn.Click += (s, e) =>
            {
                StickyNoteManager.Delete(noteId);
                RefreshStickyNotesInto(container);
                e.Handled = true;
            };

            return row;
        }

        private void OpenStickyNoteEditor(string noteId, StackPanel container)
        {
            var note = StickyNoteManager.GetById(noteId);
            if (note == null) return;

            if (_stickyNotePanelDialog == null)
                _stickyNotePanelDialog = new StickyNotePanel();

            if (_mainWindow != null)
            {
                // 便签浮窗贴着本侧边栏弹出（左停靠弹右侧、右停靠弹左侧），弹窗宽度 420
                double noteLeft = _mainWindow.GetFlyoutLeft(420);

                _stickyNotePanelDialog.Show(_mainWindow,
                    noteLeft,
                    _mainWindow.Top, 300, _mainWindow.Height,
                    note, () => RefreshStickyNotesInto(container));
            }
        }

        #endregion

        #region 拖放处理

        private void NativeModePanel_PreviewDragOver(object sender, DragEventArgs e)
        {
            // 内部分组拖拽排序不拦截
            if (e.Data.GetDataPresent("QuickGroupId")) return;
            // 顶层面板排序：交由 dynamicContent 的冒泡事件处理，此处不拦截
            if (e.Data.GetDataPresent("PanelItemId")) return;
            // 剪贴板历史→收藏拖拽：由收藏卡片自己的 DragOver/Drop 处理，此处不拦截
            if (e.Data.GetDataPresent(ClipboardDragFormat)) return;
            _quickGroupUIService?.HandleDragOver(e);
        }

        private void NativeModePanel_Drop(object sender, DragEventArgs e)
        {
            // 仅当拖放落在快捷分组容器区域内时，才交给快捷分组服务处理（加入分组）。
            // 否则不拦截 e.Handled，交由底层窗口 (MainWindow.Window_Drop) 弹出 FileDropDialog 兜底，
            // 避免拖到面板空白处时文件被静默加入分组而无任何提示。
            if (_quickGroupUIService != null && IsDropOverElement(e, _groupPanel))
            {
                _quickGroupUIService.HandleDrop(e);
            }
        }

        /// <summary>判断当前拖放位置是否落在指定元素的可视范围内</summary>
        private bool IsDropOverElement(DragEventArgs e, FrameworkElement? element)
        {
            if (element == null || !element.IsVisible) return false;
            if (element.ActualWidth <= 0 || element.ActualHeight <= 0) return false;
            Point p = e.GetPosition(element);
            return p.X >= 0 && p.Y >= 0 && p.X <= element.ActualWidth && p.Y <= element.ActualHeight;
        }

        #region 顶层面板拖拽排序（编辑模式）

        /// <summary>为编辑模式下的顶层面板挂载拖拽排序手柄（整卡片拖拽）</summary>
        /// <summary>自定义卡片标题栏标记：带此 Uid 的标题栏在可调高包装时保持固定（不参与滚动）</summary>
        private const string PanelHeaderUid = "panelHeader";

        private void DynamicContent_DragOver(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent("PanelItemId")) { HidePanelDragIndicator(); return; } // #93 长按拖拽不要求编辑模式
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            var (_, y) = GetPanelDrop(e);
            ShowPanelDragIndicator(y);
        }

        private void DynamicContent_DragLeave(object sender, DragEventArgs e) => HidePanelDragIndicator();

        private void DynamicContent_Drop(object sender, DragEventArgs e)
        {
            HidePanelDragIndicator();
            if (!e.Data.GetDataPresent("PanelItemId")) return; // #93 同上
            string draggedId = (string)e.Data.GetData("PanelItemId");
            MovePanelToIndex(draggedId, GetPanelDropIndex(e));
            e.Handled = true;
        }

        // ===== 置顶区拖放（编辑模式）：拖入置顶区 = 自动置顶，拖回滚动区 = 取消置顶 =====

        private void PinnedContent_DragOver(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent("PanelItemId")) { HidePinnedDragIndicator(); return; } // #93 同上
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            var (_, y) = GetPinnedDrop(e);
            ShowPinnedDragIndicator(y);
        }

        private void PinnedContent_DragLeave(object sender, DragEventArgs e) => HidePinnedDragIndicator();

        private void PinnedContent_Drop(object sender, DragEventArgs e)
        {
            HidePinnedDragIndicator();
            if (!e.Data.GetDataPresent("PanelItemId")) return; // #93 同上
            string draggedId = (string)e.Data.GetData("PanelItemId");
            MovePanelToPinnedIndex(draggedId, GetPinnedDrop(e).index);
            e.Handled = true;
        }

        /// <summary>根据拖放的 Y 坐标计算目标插入位置（数据层面板索引）</summary>
        private int GetPanelDropIndex(DragEventArgs e) => GetPanelDrop(e).index;

        /// <summary>根据 dynamicContent 内容坐标系中的位置计算顶层面板插入位置（以各卡片中线为界）。
        /// 返回 Panels 列表索引（供 AddPanelToGroupOrTop 使用）：存在置顶卡片时，滚动区可视索引需换算为列表索引。</summary>
        private int GetPanelInsertIndexAt(Point pos)
        {
            double y = 0; int visIdx = 0;
            foreach (UIElement uie in dynamicContent.Children)
            {
                if (uie is not FrameworkElement fe || fe.Tag is not string) continue;
                double h = fe.ActualHeight + fe.Margin.Top + fe.Margin.Bottom;
                if (pos.Y < y + h / 2) return UnpinnedVisualIndexToPanelIndex(visIdx);
                y += h; visIdx++;
            }
            return UnpinnedVisualIndexToPanelIndex(visIdx);
        }

        /// <summary>滚动区可视索引（未置顶卡片子集序号）→ Panels 列表索引</summary>
        private int UnpinnedVisualIndexToPanelIndex(int visIdx)
        {
            if (_currentWindowConfig == null) return visIdx;
            var panels = _currentWindowConfig.Panels;
            var unpinned = panels.Where(p => !p.IsPinned).ToList();
            if (visIdx >= unpinned.Count) return panels.Count;
            return panels.IndexOf(unpinned[visIdx]);
        }

        /// <summary>同时返回插入索引与该边界在 dynamicContent 内容坐标系中的 Y 位置</summary>
        private (int index, double y) GetPanelDrop(DragEventArgs e)
        {
            Point pos = e.GetPosition(dynamicContent);
            double y = 0; int panelIdx = 0;
            foreach (UIElement uie in dynamicContent.Children)
            {
                if (uie is not FrameworkElement fe || fe.Tag is not string) continue;
                double h = fe.ActualHeight + fe.Margin.Top + fe.Margin.Bottom;
                if (pos.Y < y + h / 2) return (panelIdx, y);
                y += h; panelIdx++;
            }
            return (panelIdx, y);
        }

        /// <summary>同时返回置顶区插入索引与该边界在 pinnedContent 内容坐标系中的 Y 位置</summary>
        private (int index, double y) GetPinnedDrop(DragEventArgs e)
        {
            Point pos = e.GetPosition(pinnedContent);
            double y = 0; int panelIdx = 0;
            foreach (UIElement uie in pinnedContent.Children)
            {
                if (uie is not FrameworkElement fe || fe.Tag is not string) continue;
                double h = fe.ActualHeight + fe.Margin.Top + fe.Margin.Bottom;
                if (pos.Y < y + h / 2) return (panelIdx, y);
                y += h; panelIdx++;
            }
            return (panelIdx, y);
        }

        /// <summary>将常驻叠加层指示器定位到指定边界并显示（不改变布局）</summary>
        private void ShowPanelDragIndicator(double contentY)
        {
            // dynamicContent 在 Grid 中向下偏移了其 Margin.Top，指示器与其同处一个 Grid，故需叠加该偏移
            double top = dynamicContent.Margin.Top + contentY - panelDropIndicator.Height / 2;
            if (top < 0) top = 0;
            panelDropIndicator.Margin = new Thickness(0, top, 0, 0);
            panelDropIndicator.Visibility = Visibility.Visible;
        }

        private void HidePanelDragIndicator()
        {
            panelDropIndicator.Visibility = Visibility.Collapsed;
        }

        /// <summary>将置顶区指示器定位到指定边界并显示（不改变布局）</summary>
        private void ShowPinnedDragIndicator(double contentY)
        {
            double top = pinnedContent.Margin.Top + contentY - pinnedDropIndicator.Height / 2;
            if (top < 0) top = 0;
            pinnedDropIndicator.Margin = new Thickness(0, top, 0, 0);
            pinnedDropIndicator.Visibility = Visibility.Visible;
        }

        private void HidePinnedDragIndicator()
        {
            pinnedDropIndicator.Visibility = Visibility.Collapsed;
        }

        /// <summary>将指定面板拖入滚动区目标位置并持久化（拖入滚动区即取消置顶）。
        /// insertIdx 为滚动区可视索引（未置顶卡片子集序号，含拖拽项自身）。</summary>
        private void MovePanelToIndex(string draggedId, int insertIdx)
        {
            if (_currentWindowConfig == null || _configManager == null) return;
            var panels = _currentWindowConfig.Panels;
            int oldIdx = panels.FindIndex(p => p.Id == draggedId);
            if (oldIdx < 0) return;
            var item = panels[oldIdx];
            bool wasPinned = item.IsPinned;

            // 拖拽项本身未置顶时，可视索引中包含自身占位，需先扣除；置顶项拖入滚动区则无需扣除
            if (!wasPinned)
            {
                int draggedVisIdx = panels.Where(p => !p.IsPinned).ToList().IndexOf(item);
                if (draggedVisIdx >= 0 && insertIdx > draggedVisIdx) insertIdx--;
            }

            panels.RemoveAt(oldIdx);
            item.IsPinned = false; // 拖入滚动区即取消置顶

            var unpinned = panels.Where(p => !p.IsPinned).ToList();
            if (insertIdx < 0) insertIdx = 0;
            if (insertIdx > unpinned.Count) insertIdx = unpinned.Count;
            // 可视索引 → 列表索引：末尾追加到列表尾部，否则定位到对应未置顶卡片之前
            int newIdx = insertIdx == unpinned.Count ? panels.Count : panels.IndexOf(unpinned[insertIdx]);
            // 未置顶且位置未变时无需刷新；置顶项状态已变化，必须保存并重渲染
            if (!wasPinned && newIdx == oldIdx) { panels.Insert(oldIdx, item); return; }
            panels.Insert(newIdx, item);
            _configManager.Save();
            RenderPanels();
            // 排序同步：将当前所有卡片的顺序推送到服务端
            _ = PushItemPositionsAsync();
        }

        /// <summary>将指定面板拖入置顶区目标位置并持久化（拖入置顶区即自动置顶）。
        /// insertIdx 为置顶区可视索引（置顶卡片子集序号，含拖拽项自身）。</summary>
        private void MovePanelToPinnedIndex(string draggedId, int insertIdx)
        {
            if (_currentWindowConfig == null || _configManager == null) return;
            var panels = _currentWindowConfig.Panels;
            int oldIdx = panels.FindIndex(p => p.Id == draggedId);
            if (oldIdx < 0) return;
            var item = panels[oldIdx];
            bool wasPinned = item.IsPinned;

            // 拖拽项本身已置顶时，可视索引中包含自身占位，需先扣除
            if (wasPinned)
            {
                int draggedVisIdx = panels.Where(p => p.IsPinned).ToList().IndexOf(item);
                if (draggedVisIdx >= 0 && insertIdx > draggedVisIdx) insertIdx--;
            }

            panels.RemoveAt(oldIdx);
            item.IsPinned = true; // 拖入置顶区即自动置顶

            var pinned = panels.Where(p => p.IsPinned).ToList();
            if (insertIdx < 0) insertIdx = 0;
            if (insertIdx > pinned.Count) insertIdx = pinned.Count;
            // 置顶区末尾 → 插入到最后一个置顶卡片之后（无置顶卡片时为列表最前）；否则定位到对应置顶卡片之前
            int newIdx = insertIdx == pinned.Count
                ? (pinned.Count > 0 ? panels.IndexOf(pinned[pinned.Count - 1]) + 1 : 0)
                : panels.IndexOf(pinned[insertIdx]);
            if (wasPinned && newIdx == oldIdx) { panels.Insert(oldIdx, item); return; }
            panels.Insert(newIdx, item);
            _configManager.Save();
            RenderPanels();
            // 排序同步
            _ = PushItemPositionsAsync();
        }

        /// <summary>将当前窗口内所有卡片的当前顺序推送到服务端</summary>
        private async Task PushItemPositionsAsync()
        {
            if (_currentWindowConfig == null) return;
            var serverIds = _currentWindowConfig.Panels
                .Where(p => !string.IsNullOrEmpty(p.ServerId))
                .Select(p => p.ServerId!)
                .ToList();
            if (serverIds.Count == 0) return;

            // 团队窗口的卡片排序是团队共享的，透传团队加密串由后端解析
            string? corpId = null;
            if (_currentWindowConfig.OwnerType == "team"
                && !string.IsNullOrEmpty(_currentWindowConfig.CorpId))
            {
                corpId = _currentWindowConfig.CorpId;
            }

            await Services.CloudSyncService.Instance.PushResourcePosAsync("item", serverIds, corpId).ConfigureAwait(false);
        }

        #endregion

        #endregion

        #region 事件处理

        private void AIChatButton_Click(object sender, RoutedEventArgs e)
        {
            var app = (App)Application.Current;
            var mode = app.AppSettings.AIChatMode ?? "web";
            bool loggedIn = !string.IsNullOrEmpty(app.AppSettings.AccountToken);

            // 默认网页版（未登录/未注册也直接打开）；auto：已登录用网页版，未登录用本地化；也可手动强制指定本地化（保护隐私）
            bool useWeb = mode == "web" || (mode == "auto" && loggedIn);

            if (useWeb)
            {
                if (_aiChatWebWindow != null && _aiChatWebWindow.IsLoaded)
                {
                    _aiChatWebWindow.Activate();
                    return;
                }

                _aiChatWebWindow = new SideDesk.Windows.AIChatWebWindow();
                if (_mainWindow != null)
                {
                    _aiChatWebWindow.Width = 420;
                    // 贴着被点击的侧边栏弹出（左停靠弹右侧、右停靠弹左侧），避免弹到相邻显示器
                    _aiChatWebWindow.Left = _mainWindow.GetFlyoutLeft(420);
                    _aiChatWebWindow.Top = _mainWindow.Top;
                    _aiChatWebWindow.Height = Math.Max(400, _mainWindow.Height);
                }
                _aiChatWebWindow.Show();
                return;
            }

            // 客户端内置模式
            if (_aiChatDialog == null)
                _aiChatDialog = new AIChatDialog();

            if (_aiChatDialog.IsOpen)
                return;

            if (_mainWindow != null)
            {
                _aiChatDialog.Show(_mainWindow,
                    _mainWindow.GetFlyoutLeft(500),
                    _mainWindow.Top, 400, _mainWindow.Height);
            }
        }

        private void UsageStatsButton_Click(object sender, RoutedEventArgs e)
        {
            if (_windowUsagePanel == null)
                _windowUsagePanel = new WindowUsagePanel();

            if (_windowUsagePanel.IsOpen)
                return;

            if (_mainWindow != null)
            {
                _windowUsagePanel.Show(_mainWindow,
                    _mainWindow.GetFlyoutLeft(420),
                    _mainWindow.Top, 400, _mainWindow.Height);
            }
        }

        private void TaskbarOverlayButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var windows = TaskbarOverlayManager.GetTaskbarWindows();
                if (windows.Count == 0)
                {
                    MessageBox.Show(Framework.Lang.T("nativePanel.noAvailableTaskbarWindows"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                Window pickerDialog = new Window
                {
                    Title = Framework.Lang.T("common.selectWindow"),
                    Width = 800,
                    Height = 540,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    ResizeMode = ResizeMode.CanResize,
                    Owner = _mainWindow,
                    Background = (Brush)FindResource("BrushDialogBG")
                };

                // 主布局：左 = 已锁定列表，右 = 可选窗口列表 + 按钮
                var grid = new Grid { Margin = new Thickness(15) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(290) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                // ===== 左侧：已锁定窗口列表 =====
                var leftPanel = new DockPanel();
                Grid.SetColumn(leftPanel, 0);
                var leftHeader = new Emoji.Wpf.TextBlock
                {
                    Text = Framework.Lang.T("nativePanel.lockedWindowList"),
                    FontSize = FS(14),
                    FontWeight = FontWeights.Bold,
                    Margin = new Thickness(0, 0, 0, 8)
                };
                DockPanel.SetDock(leftHeader, Dock.Top);
                leftPanel.Children.Add(leftHeader);

                var lockedListBox = new ListBox { Margin = new Thickness(0, 0, 0, 8) };
                DockPanel.SetDock(lockedListBox, Dock.Top);

                var lockedBtnPanel = new StackPanel { Orientation = Orientation.Horizontal };
                DockPanel.SetDock(lockedBtnPanel, Dock.Bottom);
                var deleteRuleBtn = new Button { Content = Framework.Lang.T("nativePanel.deleteRule"), Width = 90, Height = 28, Margin = new Thickness(0, 0, 8, 0) };
                var refreshLockedBtn = new Button { Content = Framework.Lang.T("common.refresh"), Width = 60, Height = 28 };
                lockedBtnPanel.Children.Add(deleteRuleBtn);
                lockedBtnPanel.Children.Add(refreshLockedBtn);
                leftPanel.Children.Add(lockedBtnPanel);
                leftPanel.Children.Add(lockedListBox);

                Action reloadLocked = () =>
                {
                    lockedListBox.Items.Clear();
                    var rules = TitleLockRuleManager.GetAll();
                    foreach (var r in rules)
                    {
                        var rowPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2) };

                        ImageSource? iconSrc = null;
                        if (!string.IsNullOrEmpty(r.ExecutableDir) && !string.IsNullOrEmpty(r.ProcessName))
                        {
                            try
                            {
                                string exeGuess = System.IO.Path.Combine(r.ExecutableDir, r.ProcessName + ".exe");
                                iconSrc = GetExeIconSource(exeGuess);
                            }
                            catch { }
                        }
                        if (iconSrc != null)
                        {
                            rowPanel.Children.Add(new Image
                            {
                                Source = iconSrc,
                                Width = 20,
                                Height = 20,
                                Margin = new Thickness(0, 0, 8, 0),
                                VerticalAlignment = VerticalAlignment.Center
                            });
                        }
                        else
                        {
                            rowPanel.Children.Add(new System.Windows.Shapes.Rectangle
                            {
                                Width = 20,
                                Height = 20,
                                Margin = new Thickness(0, 0, 8, 0),
                                Fill = Brushes.Transparent
                            });
                        }

                        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                        string head = $"[{r.LockText}]  {r.ProcessName}";
                        sp.Children.Add(new Emoji.Wpf.TextBlock
                        {
                            Text = head,
                            FontWeight = FontWeights.Bold,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        });
                        string detail = !string.IsNullOrEmpty(r.MatchPattern)
                            ? Framework.Lang.TF("window.matchModeDetail", r.MatchMode == TitleMatchMode.Equals ? Framework.Lang.T("common.equals") : Framework.Lang.T("common.contains"), r.MatchPattern)
                            : Framework.Lang.TF("window.originalTitle", r.OriginalTitle);
                        sp.Children.Add(new Emoji.Wpf.TextBlock
                        {
                            Text = detail,
                            Foreground = (Brush)FindResource("BrushTextSec"),
                            FontSize = 11,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        });
                        rowPanel.Children.Add(sp);

                        lockedListBox.Items.Add(new ListBoxItem { Content = rowPanel, Tag = r });
                    }
                    if (lockedListBox.Items.Count == 0)
                    {
                        lockedListBox.Items.Add(new ListBoxItem
                        {
                            Content = new Emoji.Wpf.TextBlock
                            {
                                Text = Framework.Lang.T("nativePanel.noLockRules"),
                                Foreground = (Brush)FindResource("BrushTextMuted"),
                                FontStyle = FontStyles.Italic
                            },
                            IsHitTestVisible = false
                        });
                    }
                };
                reloadLocked();

                deleteRuleBtn.Click += (s, ev) =>
                {
                    if (lockedListBox.SelectedItem is ListBoxItem li && li.Tag is TitleLockRule selRule)
                    {
                        if (MessageBox.Show(Framework.Lang.TF("nativePanel.deleteRuleNoteOnly", selRule.LockText, selRule.ProcessName),
                            Framework.Lang.T("nativePanel.confirmDeletion"), MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
                        {
                            TitleLockRuleManager.RemoveExact(selRule);
                            reloadLocked();
                        }
                    }
                    else
                    {
                        MessageBox.Show(Framework.Lang.T("nativePanel.selectRuleToDelete"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                };
                refreshLockedBtn.Click += (s, ev) => reloadLocked();

                grid.Children.Add(leftPanel);

                // ===== 右侧：可选窗口 =====
                var rightPanel = new DockPanel();
                Grid.SetColumn(rightPanel, 2);
                var rightHeader = new Emoji.Wpf.TextBlock
                {
                    Text = Framework.Lang.T("nativePanel.pickWindowToLockTaskbarTitle"),
                    FontSize = FS(14),
                    FontWeight = FontWeights.Bold,
                    Margin = new Thickness(0, 0, 0, 8)
                };
                DockPanel.SetDock(rightHeader, Dock.Top);
                rightPanel.Children.Add(rightHeader);

                var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                DockPanel.SetDock(btnPanel, Dock.Bottom);
                var cancelBtn = new Button { Content = Framework.Lang.T("common.cancel"), Width = 80, Height = 30, Margin = new Thickness(0, 0, 10, 0) };
                cancelBtn.Click += (s, ev) => pickerDialog.Close();
                var okBtn = new Button { Content = Framework.Lang.T("common.nextStep"), Width = 80, Height = 30, IsDefault = true };
                btnPanel.Children.Add(cancelBtn);
                btnPanel.Children.Add(okBtn);
                rightPanel.Children.Add(btnPanel);

                var listBox = new ListBox { Margin = new Thickness(0, 0, 0, 8) };
                foreach (var w in windows)
                {
                    var itemPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2) };
                    if (w.Icon != null)
                    {
                        itemPanel.Children.Add(new Image
                        {
                            Source = w.Icon,
                            Width = 20,
                            Height = 20,
                            Margin = new Thickness(0, 0, 8, 0)
                        });
                    }
                    var textPanel = new StackPanel();
                    textPanel.Children.Add(new Emoji.Wpf.TextBlock
                    {
                        Text = w.Title,
                        FontWeight = FontWeights.Bold,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxWidth = 420
                    });
                    textPanel.Children.Add(new Emoji.Wpf.TextBlock
                    {
                        Text = w.ProcessName,
                        Foreground = (Brush)FindResource("BrushTextSec"),
                        FontSize = FS(11),
                    });
                    itemPanel.Children.Add(textPanel);

                    var item = new ListBoxItem { Content = itemPanel, Tag = w };
                    listBox.Items.Add(item);
                }
                rightPanel.Children.Add(listBox);

                okBtn.Click += (s, ev) =>
                {
                    if (listBox.SelectedItem == null)
                    {
                        MessageBox.Show(Framework.Lang.T("nativePanel.pleaseSelectAWindow"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    var selected = (TaskbarOverlayManager.WindowInfo)((ListBoxItem)listBox.SelectedItem).Tag;
                    pickerDialog.Close();
                    ShowOverlayEditor(selected);
                };

                grid.Children.Add(rightPanel);

                pickerDialog.Content = grid;
                pickerDialog.ShowDialog();
            }
            catch (Exception ex)
            {
                MessageBox.Show(Framework.Lang.TF("nativePanel.taskbarMarkerError", ex.Message), Framework.Lang.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ShowOverlayEditor(TaskbarOverlayManager.WindowInfo window)
        {
            var dialog = new LockTitleDialog(window) { Owner = _mainWindow };
            dialog.ShowDialog();
        }

        /// <summary>从 exe 路径提取图标；路径无效或提取失败返回 null。</summary>
        private static ImageSource? GetExeIconSource(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return null;
            try
            {
                if (!System.IO.File.Exists(exePath)) return null;
                using (var icon = System.Drawing.Icon.ExtractAssociatedIcon(exePath))
                {
                    if (icon == null) return null;
                    var src = Imaging.CreateBitmapSourceFromHIcon(
                        icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    if (src.CanFreeze) src.Freeze();
                    return src;
                }
            }
            catch { return null; }
        }

        #endregion

        #region 右键菜单事件处理

        /// <summary>
        /// "显示设置"菜单展开时动态填充可切换的显示选项（工具栏显示开关）
        /// </summary>
        private void DisplaySettingsMenu_SubmenuOpened(object sender, RoutedEventArgs e)
        {
            var menu = sender as MenuItem;
            if (menu == null) return;

            menu.Items.Clear();

            // 工具显示开关（按窗口配置）：勾选 = 底部工具栏显示对应工具按钮
            if (_currentWindowConfig != null)
            {
                var toolDisplays = new (string Key, string Header, Action Action)[]
                {
                    ("ClipboardHistory", Framework.Lang.T("nativePanel.clipboardHistory"), ShowClipboardHistoryTool),
                    ("AIChat",           Framework.Lang.T("nativePanel.aiAssistant"),    ShowAIChatTool),
                    ("VoiceInput",       Framework.Lang.T("nativePanel.voiceInput"),  ShowVoiceInputTool)
                };
                foreach (var (key, header, action) in toolDisplays)
                {
                    string k = key;
                    Action act = action;
                    var mi = new MenuItem
                    {
                        Header = header,
                        IsCheckable = true,
                        IsChecked = _currentWindowConfig.EnabledTools.Contains(k),
                        Tag = k
                    };
                    mi.Click += (s, ev) => ToggleTool(k, mi.IsChecked, act);
                    menu.Items.Add(mi);
                }

                // 每条侧边栏独立开关：鼠键记录器（开启才安装钩子计数并显示状态栏；关闭不记录不显示）
                if (menu.Items.Count > 0) menu.Items.Add(new Separator());
                var recorderMi = new MenuItem
                {
                    Header = Framework.Lang.T("nativePanel.keyMouseRecorder"),
                    IsCheckable = true,
                    IsChecked = _currentWindowConfig.KeyMouseRecorderEnabled
                };
                recorderMi.Click += (s, ev) =>
                {
                    _currentWindowConfig.KeyMouseRecorderEnabled = recorderMi.IsChecked;
                    _configManager?.Save();
                    ApplyKeyMouseRecorderState();
                };
                menu.Items.Add(recorderMi);
            }
        }

        private void ToggleHideModuleFrame_Click(object sender, RoutedEventArgs e)
        {
            var menuItem = sender as MenuItem;
            AppSettings.Instance.HideModuleFrame = menuItem?.IsChecked ?? false;
            AppSettings.Instance.Save();
            RenderPanels();
        }

        private void ToggleEditMode_Click(object sender, RoutedEventArgs e)
        {
            var menuItem = sender as MenuItem;
            _isEditMode = menuItem?.IsChecked ?? false;

            // 保存到当前窗口配置
            if (_currentWindowConfig != null)
            {
                _currentWindowConfig.IsEditMode = _isEditMode;
                _configManager?.Save();
            }

            RenderPanels();
        }

        #endregion

        #region 布局与屏幕切换

        /// <summary>
        /// 右键菜单打开时，同步勾选状态（编辑模式、隐藏卡片外框）并记录插入位置
        /// </summary>
        private void ContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            // 记录右键点击位置对应的插入索引（用于“添加卡片”时插入到两卡片之间）
            _pendingInsertIndex = null;
            try { _pendingInsertIndex = GetPanelInsertIndexAt(Mouse.GetPosition(dynamicContent)); }
            catch { _pendingInsertIndex = null; }

            // 同步编辑模式 checkbox 状态
            editModeMenu.IsChecked = _isEditMode;

            // 同步“隐藏卡片外框”勾选状态
            hideModuleFrameMenu.IsChecked = AppSettings.Instance.HideModuleFrame;

            // 设置屏幕菜单勾选（已移除）
        }

        #endregion

        #region 数据看板面板

        private UIElement BuildDataDashboardWidget(PanelItem item)
        {
            item.DashboardItems ??= new List<DataDashboardItem>();

            // 数据项容器：根据 DashboardColumns 使用 UniformGrid 实现多列等宽布局
            int cols = Math.Clamp(item.DashboardColumns, 1, 4);
            var contentPanel = new System.Windows.Controls.Primitives.UniformGrid { Columns = cols };

            // 数据项列表
            if (item.DashboardItems != null && item.DashboardItems.Count > 0)
            {
                foreach (var dashItem in item.DashboardItems)
                {
                    var card = new StackPanel
                    {
                        Margin = new Thickness(4, 4, 4, 4),
                        Cursor = Cursors.Hand,
                        Background = Brushes.Transparent,
                    };

                    var labelBlock = new Emoji.Wpf.TextBlock
                    {
                        Text = dashItem.Label,
                        FontSize = dashItem.LabelFontSize > 0 ? dashItem.LabelFontSize : 11,
                        FontWeight = dashItem.LabelBold ? FontWeights.Bold : FontWeights.Normal,
                        Foreground = ApplyDashColor(dashItem.LabelColor, "BrushTextSec")
                    };
                    card.Children.Add(labelBlock);

                    var valueBlock = new Emoji.Wpf.TextBlock
                    {
                        Text = dashItem.Value ?? "--",
                        FontSize = dashItem.ValueFontSize > 0 ? dashItem.ValueFontSize : 16,
                        FontWeight = dashItem.ValueBold ? FontWeights.Bold : FontWeights.Normal,
                        Foreground = ApplyDashColor(dashItem.ValueColor, "BrushTextMain"),
                        Tag = dashItem.Id
                    };
                    card.Children.Add(valueBlock);

                    // 应用水平对齐（标题/值各自对齐）与值格式
                    ApplyDashboardItemStyle(dashItem, card, labelBlock, valueBlock);

                    // 右键菜单：立即更新数据 + 删除数据项
                    var capturedDash = dashItem;
                    var dashItemMenu = new ContextMenu();

                    var refreshItem = new MenuItem { Header = Framework.Lang.T("data.updateNow") };
                    refreshItem.Click += async (s, e) =>
                    {
                        try
                        {
                            // 引用项刷新其指向的实际轮询数据项
                            var target = string.IsNullOrEmpty(capturedDash.RefVarKey)
                                ? capturedDash
                                : Services.DataPollingService.Instance.FindItemByVarKey(capturedDash.RefVarKey) ?? capturedDash;
                            await Services.DataPollingService.Instance.RefreshItemAsync(target);
                        }
                        catch (Exception ex) { Framework.RuntimeLog.Debug($"[DataDashboard] manual refresh failed {capturedDash.Label}: {ex.Message}"); }
                    };
                    dashItemMenu.Items.Add(refreshItem);

                    var editStyleItem = new MenuItem { Header = Framework.Lang.T("nativePanel.editStyle") };
                    editStyleItem.Click += (s, e) =>
                    {
                        if (ShowDashboardItemStyleDialog(capturedDash))
                        {
                            // 定向更新当前数据项卡片的样式，避免 RenderPanels() 全量重建导致整个窗口重载
                            ApplyDashboardItemStyle(capturedDash, card, labelBlock, valueBlock);
                        }
                    };
                    dashItemMenu.Items.Add(editStyleItem);

                    var editItem = new MenuItem { Header = Framework.Lang.T("nativePanel.editDataItem") };
                    editItem.Click += (s, e) =>
                    {
                        var group = ShowAddDashboardItemDialog(capturedDash);
                        if (group != null && group.Count > 0)
                        {
                            // 整组对账：移除被编辑项所在旧分组，原位插入新分组
                            var oldGroupId = capturedDash.DashboardGroupId;
                            int idx = item.DashboardItems?.IndexOf(capturedDash) ?? -1;
                            if (item.DashboardItems != null)
                            {
                                item.DashboardItems.RemoveAll(d =>
                                    d.Id == capturedDash.Id
                                    || (!string.IsNullOrEmpty(oldGroupId) && d.DashboardGroupId == oldGroupId));
                                if (idx < 0 || idx > item.DashboardItems.Count) idx = item.DashboardItems.Count;
                                item.DashboardItems.InsertRange(idx, group);
                            }
                            _configManager?.Save();
                            if (_configManager != null) Services.DataPollingService.Instance.SyncFromConfigs(_configManager);
                            // 组结构/引用目标可能变化，统一重建 UI 重新订阅
                            RenderPanels();
                        }
                    };
                    dashItemMenu.Items.Add(editItem);

                    var dashItemDel = new MenuItem { Header = Framework.Lang.T("nativePanel.deleteDataItem") };
                    dashItemDel.Click += (s, e) =>
                    {
                        item.DashboardItems?.Remove(capturedDash);
                        _configManager?.Save();
                        if (_configManager != null) Services.DataPollingService.Instance.SyncFromConfigs(_configManager);
                        RenderPanels();
                    };
                    dashItemMenu.Items.Add(dashItemDel);
                    card.ContextMenu = dashItemMenu;

                    // 点击卡片以 app 模式打开目标网址（干净独立窗口，不在主浏览器开标签页）
                    card.MouseLeftButtonUp += (s, e) =>
                    {
                        Services.DataPollingService.Instance.OpenItemUrlInAppMode(capturedDash);
                    };

                    contentPanel.Children.Add(card);

                    // 启动定时刷新
                    StartDashboardItemRefresh(dashItem, valueBlock);
                }
            }
            else
            {
                contentPanel.Children.Add(new Emoji.Wpf.TextBlock
                {
                    Text = Framework.Lang.T("nativePanel.noDataItemsEdit"),
                    FontSize = 12,
                    Foreground = (Brush)FindResource("BrushTextMuted"),
                    Margin = new Thickness(0, 4, 0, 4)
                });
            }

            // 添加数据项回调
            void AddDashItem()
            {
                var newItem = ShowAddDashboardItemDialog();
                if (newItem != null)
                {
                    // 重复添加拦截：同一数据源（同模板/同网址+选择器，且同浏览器+Profile）已存在则拒绝；
                    // 浏览器或 Profile 不一致则身份不同、天然放行（允许不同会话并行取数）
                    var dup = newItem.FirstOrDefault(d => Services.DataPollingService.Instance.IsDuplicateSource(d));
                    if (dup != null)
                    {
                        MessageBox.Show(Framework.Lang.T("settings.dashboardSourceAlreadyAdded"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    item.DashboardItems ??= new List<DataDashboardItem>();
                    item.DashboardItems.AddRange(newItem);
                    _configManager?.Save();
                    if (_configManager != null) Services.DataPollingService.Instance.SyncFromConfigs(_configManager);
                    RenderPanels();
                }
            }

            // SkipWrapper：分组内直接返回内容
            if (item.SkipWrapper)
            {
                if (_isEditMode)
                {
                    var addBtn = new Button
                    {
                        Content = Framework.Lang.T("nativePanel.addDataItemButton"),
                        Background = Brushes.Transparent,
                        Foreground = (Brush)FindResource("BrushAccent"),
                        BorderThickness = new Thickness(0),
                        Cursor = Cursors.Hand,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Margin = new Thickness(0, 6, 0, 0)
                    };
                    addBtn.Click += (s, e) => AddDashItem();
                    var sp = new StackPanel();
                    sp.Children.Add(contentPanel);
                    sp.Children.Add(addBtn);
                    return sp;
                }
                return contentPanel;
            }

            // 基于 ModuleControl 基础组件包装
            var module = CreateModuleControl(Framework.Lang.T("nativePanel.dataDashboardAlt"), item);

            var addMenuItem = new MenuItem { Header = Framework.Lang.T("nativePanel.addDataItem") };
            addMenuItem.Click += (s, e) => AddDashItem();
            module.AddCustomMenuItem(addMenuItem);

            // 布局子菜单：几列
            var layoutMenu = new MenuItem { Header = Framework.Lang.T("common.layout") };
            for (int n = 1; n <= 4; n++)
            {
                var colItem = new MenuItem { Header = Framework.Lang.TF("nativePanel.columnCountValue", n), IsCheckable = true, IsChecked = cols == n };
                int colCount = n;
                colItem.Click += (s, e) =>
                {
                    item.DashboardColumns = colCount;
                    _configManager?.Save();
                    RenderPanels();
                };
                layoutMenu.Items.Add(colItem);
            }
            module.AddCustomMenuItem(layoutMenu);

            module.SetContent(contentPanel);
            return module;
        }

        /// <summary>根据自定义颜色字符串或回退到主题资源获取 Brush</summary>
        private Brush ApplyDashColor(string? customColor, string fallbackResourceKey)
        {
            if (!string.IsNullOrEmpty(customColor))
            {
                try { return (SolidColorBrush)new BrushConverter().ConvertFrom(customColor)!; }
                catch { }
            }
            return (Brush)FindResource(fallbackResourceKey);
        }

        /// <summary>
        /// 按格式渲染值文本：{0} 或「变量」代表本项的值；{变量名}（如 {qoder.count}）替换为对应变量的当前值；
        /// 无任何占位符时格式作前缀；留空格式直接显示值。
        /// </summary>
        private static readonly System.Text.RegularExpressions.Regex _dashFmtPlaceholderRegex =
            new(@"\{([^{}]+)\}", System.Text.RegularExpressions.RegexOptions.Compiled);

        private static string FormatDashValue(string? rawValue, string? format)
        {
            var v = string.IsNullOrEmpty(rawValue) ? "--" : rawValue;
            if (string.IsNullOrWhiteSpace(format)) return v;
            var fmt = format!;
            if (!fmt.Contains('{')) return fmt + v;
            return _dashFmtPlaceholderRegex.Replace(fmt, m =>
            {
                var key = m.Groups[1].Value.Trim();
                if (key == "0" || key == "变量") return v;
                var src = Services.DataPollingService.Instance.FindItemByVarKey(key);
                return string.IsNullOrEmpty(src?.Value) ? "--" : src!.Value;
            });
        }

        /// <summary>格式是否引用了其他变量（{变量名}，排除 {0}/变量 这类自身值占位符）；引用时需在任意数据更新时重算文本</summary>
        private static bool FormatHasVarReference(string? format)
        {
            if (string.IsNullOrWhiteSpace(format) || !format.Contains('{')) return false;
            foreach (System.Text.RegularExpressions.Match m in _dashFmtPlaceholderRegex.Matches(format))
            {
                var key = m.Groups[1].Value.Trim();
                if (key != "0" && key != "变量") return true;
            }
            return false;
        }

        /// <summary>数据项样式编辑弹窗</summary>
        private bool ShowDashboardItemStyleDialog(DataDashboardItem dashItem)
        {
            var dialog = new Window
            {
                Title = Framework.Lang.T("nativePanel.editStylePrefix") + dashItem.Label,
                Width = 360,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Background = (Brush)FindResource("BrushDialogBG"),
                Foreground = (Brush)FindResource("BrushTextMain"),
                Owner = Window.GetWindow(this)
            };
            dialog.SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(dialog);

            var root = new StackPanel { Margin = new Thickness(20) };

            // 标题
            root.Children.Add(new TextBlock
            {
                Text = Framework.Lang.T("nativePanel.editDataBlockStyle"),
                FontWeight = FontWeights.Bold,
                FontSize = FS(15),
                Margin = new Thickness(0, 0, 0, 16),
                Foreground = (Brush)FindResource("BrushTextMain")
            });

            var textBoxStyle = (Style)FindResource("GlobalTextBoxStyle");
            var comboStyle = (Style)FindResource("GlobalComboBoxStyle");

            var presetColors = new[]
            {
                "#FFFFFF", "#CCCCCC", "#999999", "#666666", "#333333", "#000000",
                "#E74C3C", "#E67E22", "#F39C12", "#F1C40F", "#2ECC71", "#1ABC9C",
                "#3498DB", "#2980B9", "#9B59B6", "#8E44AD", "#34495E", "#1A1A2E"
            };

            string? labelSelectedColor = dashItem.LabelColor;
            string? valueSelectedColor = dashItem.ValueColor;

            // 构建颜色选择器控件（色块按钮 + 弹出预设色板 + 手动输入）
            (Border swatchBtn, TextBox hexBox) BuildColorPicker(string? currentColor)
            {
                // 右侧 hex 输入框（先声明，供 popup 回调使用）
                var hexBox = new TextBox { Text = currentColor ?? "", Style = textBoxStyle, Width = 110 };

                // 色块按钮（包一层容器作为 Popup PlacementTarget，避免逻辑树冲突）
                var swatchWrapper = new Border { Padding = new Thickness(0), Margin = new Thickness(0, 0, 8, 0) };
                var swatch = new Border
                {
                    Width = 28, Height = 28,
                    CornerRadius = Services.ThemeTokens.Radius(4),
                    BorderBrush = (Brush)FindResource("BrushBorder"),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand
                };
                swatchWrapper.Child = swatch;

                void UpdateSwatch()
                {
                    if (string.IsNullOrEmpty(currentColor))
                        swatch.Background = (Brush)FindResource("BrushInputBG");
                    else
                    {
                        try { swatch.Background = (SolidColorBrush)new BrushConverter().ConvertFrom(currentColor)!; }
                        catch { swatch.Background = (Brush)FindResource("BrushInputBG"); }
                    }
                }
                UpdateSwatch();

                // 弹出色板
                var popup = new System.Windows.Controls.Primitives.Popup
                {
                    PlacementTarget = swatchWrapper,
                    Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
                    AllowsTransparency = true,
                    StaysOpen = false
                };
                var pickerPanel = new Border
                {
                    Background = (Brush)FindResource("BrushDialogBG"),
                    BorderBrush = (Brush)FindResource("BrushBorder"),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(8)
                };
                var pickerContent = new StackPanel();
                var colorGrid = new WrapPanel { Width = 180 };
                foreach (var c in presetColors)
                {
                    var cell = new Border
                    {
                        Width = 24, Height = 24,
                        Margin = new Thickness(2),
                        CornerRadius = Services.ThemeTokens.Radius(3),
                        Background = (SolidColorBrush)new BrushConverter().ConvertFrom(c)!,
                        BorderBrush = Brushes.Transparent,
                        BorderThickness = new Thickness(2),
                        Cursor = Cursors.Hand
                    };
                    cell.MouseLeftButtonUp += (s, e) =>
                    {
                        currentColor = c;
                        hexBox.Text = c;
                        UpdateSwatch();
                        popup.IsOpen = false;
                    };
                    colorGrid.Children.Add(cell);
                }
                pickerContent.Children.Add(colorGrid);

                // 自定义颜色输入
                var customDock = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
                var customLabel = new TextBlock { Text = Framework.Lang.T("settings.custom"), VerticalAlignment = VerticalAlignment.Center, FontSize = 11 };
                DockPanel.SetDock(customLabel, Dock.Left);
                customDock.Children.Add(customLabel);
                var customBox = new TextBox { Width = 100, FontSize = 11, Style = textBoxStyle };
                customDock.Children.Add(customBox);
                var applyBtn = new Button
                {
                    Content = Framework.Lang.T("common.apps"), FontSize = FS(10), Padding = new Thickness(6, 2, 6, 2),
                    Margin = new Thickness(4, 0, 0, 0),
                    Style = (Style)FindResource("GhostButtonStyle")
                };
                applyBtn.Click += (s, e) =>
                {
                    var txt = customBox.Text.Trim();
                    if (!string.IsNullOrEmpty(txt))
                    {
                        currentColor = txt;
                        hexBox.Text = txt;
                        UpdateSwatch();
                    }
                };
                DockPanel.SetDock(applyBtn, Dock.Right);
                customDock.Children.Add(applyBtn);
                pickerContent.Children.Add(customDock);
                pickerPanel.Child = pickerContent;

                popup.Child = pickerPanel;

                swatch.MouseLeftButtonUp += (s, e) => { popup.IsOpen = !popup.IsOpen; };

                hexBox.TextChanged += (s, e) =>
                {
                    currentColor = hexBox.Text.Trim();
                    UpdateSwatch();
                };

                // 不添加到任何父容器，由调用方负责布局
                return (swatchWrapper, hexBox);
            }

            // 标题（颜色 + 字号 + 粗体 同一行）
            var labelRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var labelRowLabel = new TextBlock { Text = Framework.Lang.T("common.titleLabel"), Width = 50, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(labelRowLabel, Dock.Left);
            labelRow.Children.Add(labelRowLabel);
            var (labelSwatch, labelHexBox) = BuildColorPicker(labelSelectedColor);
            labelRow.Children.Add(labelSwatch);
            labelRow.Children.Add(labelHexBox);
            var labelSizeBox = new TextBox
            {
                Text = dashItem.LabelFontSize > 0 ? dashItem.LabelFontSize.ToString() : "12",
                Style = textBoxStyle, Width = 70, Margin = new Thickness(8, 0, 0, 0)
            };
            DockPanel.SetDock(labelSizeBox, Dock.Right);
            labelRow.Children.Add(labelSizeBox);
            var labelBoldCheck = new CheckBox
            {
                Content = Framework.Lang.T("common.bold"), IsChecked = dashItem.LabelBold,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
                Style = (Style)FindResource("DarkCheckBoxStyle"),
                ToolTip = Framework.Lang.T("nativePanel.titleTextBold")
            };
            DockPanel.SetDock(labelBoldCheck, Dock.Right);
            labelRow.Children.Add(labelBoldCheck);
            root.Children.Add(labelRow);

            // 数据（颜色 + 字号 + 粗体 同一行）
            var valueRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var valueRowLabel = new TextBlock { Text = Framework.Lang.T("common.data"), Width = 50, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(valueRowLabel, Dock.Left);
            valueRow.Children.Add(valueRowLabel);
            var (valueSwatch, valueHexBox) = BuildColorPicker(valueSelectedColor);
            valueRow.Children.Add(valueSwatch);
            valueRow.Children.Add(valueHexBox);
            var valueSizeBox = new TextBox
            {
                Text = dashItem.ValueFontSize > 0 ? dashItem.ValueFontSize.ToString() : "16",
                Style = textBoxStyle, Width = 70, Margin = new Thickness(8, 0, 0, 0)
            };
            DockPanel.SetDock(valueSizeBox, Dock.Right);
            valueRow.Children.Add(valueSizeBox);
            var valueBoldCheck = new CheckBox
            {
                Content = Framework.Lang.T("common.bold"), IsChecked = dashItem.ValueBold,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
                Style = (Style)FindResource("DarkCheckBoxStyle"),
                ToolTip = Framework.Lang.T("nativePanel.valueTextBold")
            };
            DockPanel.SetDock(valueBoldCheck, Dock.Right);
            valueRow.Children.Add(valueBoldCheck);
            root.Children.Add(valueRow);

            // 水平对齐
            var alignDock = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var alignLabel = new TextBlock { Text = Framework.Lang.T("nativePanel.horizontalAlignmentLabel"), Width = 70, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(alignLabel, Dock.Left);
            alignDock.Children.Add(alignLabel);
            var alignCombo = new ComboBox { Style = comboStyle };
            alignCombo.Items.Add(Framework.Lang.T("nativePanel.alignLeft"));
            alignCombo.Items.Add(Framework.Lang.T("nativePanel.center"));
            alignCombo.Items.Add(Framework.Lang.T("nativePanel.alignRight"));
            alignCombo.SelectedIndex = dashItem.HorizontalAlignment switch
            {
                "Center" => 1,
                "Right" => 2,
                _ => 0
            };
            alignDock.Children.Add(alignCombo);
            root.Children.Add(alignDock);

            // 值格式（可选）：{0} 或「变量」代表值，如 你好：{0}
            var fmtDock = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var fmtLabel = new TextBlock { Text = Framework.Lang.T("cloudDrive.formatLabel"), Width = 70, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(fmtLabel, Dock.Left);
            fmtDock.Children.Add(fmtLabel);
            var fmtBox = new TextBox { Text = dashItem.ValueFormat ?? "", Style = textBoxStyle };
            fmtDock.Children.Add(fmtBox);
            root.Children.Add(fmtDock);
            root.Children.Add(new TextBlock
            {
                Text = Framework.Lang.T("nativePanel.valueFormatHint"),
                FontSize = 11,
                Foreground = (Brush)FindResource("BrushTextMuted"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(70, 0, 0, 16)
            });

            // 提示
            root.Children.Add(new TextBlock
            {
                Text = Framework.Lang.T("nativePanel.colorSwatchHint"),
                FontSize = 11,
                Foreground = (Brush)FindResource("BrushTextMuted"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 16)
            });

            // 按钮
            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var okBtn = new Button { Content = Framework.Lang.T("common.ok"), Width = 70, Margin = new Thickness(0, 0, 10, 0), Style = (Style)FindResource("PrimaryButtonStyle") };
            var cancelBtn = new Button { Content = Framework.Lang.T("common.cancel"), Width = 70, Style = (Style)FindResource("StandardButtonStyle") };
            okBtn.Click += (s, e) =>
            {
                dashItem.LabelColor = labelHexBox.Text.Trim();
                dashItem.ValueColor = valueHexBox.Text.Trim();
                if (double.TryParse(labelSizeBox.Text.Trim(), out double ls) && ls > 0) dashItem.LabelFontSize = ls;
                else dashItem.LabelFontSize = 0;
                if (double.TryParse(valueSizeBox.Text.Trim(), out double vs) && vs > 0) dashItem.ValueFontSize = vs;
                else dashItem.ValueFontSize = 0;
                dashItem.LabelBold = labelBoldCheck.IsChecked ?? false;
                dashItem.ValueBold = valueBoldCheck.IsChecked ?? false;
                dashItem.HorizontalAlignment = alignCombo.SelectedIndex switch
                {
                    1 => "Center",
                    2 => "Right",
                    _ => ""
                };
                dashItem.ValueFormat = fmtBox.Text.Trim();
                _configManager?.Save();
                dialog.DialogResult = true;
            };
            cancelBtn.Click += (s, e) => dialog.Close();
            btnPanel.Children.Add(okBtn);
            btnPanel.Children.Add(cancelBtn);
            root.Children.Add(btnPanel);

            dialog.Content = root;
            return dialog.ShowDialog() == true;
        }

        /// <summary>
        /// 将数据项的样式（颜色/字号/粗体/水平对齐）应用到对应卡片控件。
        /// 供「编辑样式」对话框确认后定向刷新使用，避免 RenderPanels() 全量重建整个窗口。
        /// </summary>
        private void ApplyDashboardItemStyle(DataDashboardItem dashItem, StackPanel card, Emoji.Wpf.TextBlock labelBlock, Emoji.Wpf.TextBlock valueBlock)
        {
            labelBlock.FontSize = dashItem.LabelFontSize > 0 ? dashItem.LabelFontSize : 11;
            labelBlock.FontWeight = dashItem.LabelBold ? FontWeights.Bold : FontWeights.Normal;
            labelBlock.Foreground = ApplyDashColor(dashItem.LabelColor, "BrushTextSec");

            valueBlock.FontSize = dashItem.ValueFontSize > 0 ? dashItem.ValueFontSize : 16;
            valueBlock.FontWeight = dashItem.ValueBold ? FontWeights.Bold : FontWeights.Normal;
            valueBlock.Foreground = ApplyDashColor(dashItem.ValueColor, "BrushTextMain");

            // 水平对齐：卡片占满单元格，标题与值各自独立对齐（居中时文字真正居中）
            var hAlign = dashItem.HorizontalAlignment;
            var blockAlign = hAlign == "Center" ? HorizontalAlignment.Center
                           : hAlign == "Right" ? HorizontalAlignment.Right
                           : HorizontalAlignment.Left;
            var textAlign = hAlign == "Center" ? TextAlignment.Center
                          : hAlign == "Right" ? TextAlignment.Right
                          : TextAlignment.Left;
            card.HorizontalAlignment = HorizontalAlignment.Stretch;
            labelBlock.HorizontalAlignment = blockAlign;
            labelBlock.TextAlignment = textAlign;
            valueBlock.HorizontalAlignment = blockAlign;
            valueBlock.TextAlignment = textAlign;

            // 值格式：按格式重新渲染当前值（引用项取被引用数据项的值）
            var displayItem = dashItem;
            if (!string.IsNullOrEmpty(dashItem.RefVarKey))
            {
                var source = Services.DataPollingService.Instance.FindItemByVarKey(dashItem.RefVarKey);
                if (source != null) displayItem = source;
            }
            valueBlock.Text = FormatDashValue(displayItem.Value, dashItem.ValueFormat);
        }

        /// <summary>
        /// 面板只负责展示：订阅中央轮询服务 DataPollingService 的数据更新事件，不再自行定时抓取。
        /// 引用项（RefVarKey 非空）订阅其引用的实际轮询数据项的更新。
        /// </summary>
        private void StartDashboardItemRefresh(DataDashboardItem dashItem, Emoji.Wpf.TextBlock valueBlock)
        {
            // 引用项：解析被引用的运行中数据项作为实际展示数据源（找不到时展示自身持久化值/--）
            var displayItem = dashItem;
            if (!string.IsNullOrEmpty(dashItem.RefVarKey))
            {
                var source = Services.DataPollingService.Instance.FindItemByVarKey(dashItem.RefVarKey);
                if (source != null) displayItem = source;
            }

            var valueFormat = dashItem.ValueFormat;
            // 格式引用了其他变量（如 {qoder.count}）时，任意数据项更新都需重算文本（变量值可能后到/先更新）
            var hasVarRef = FormatHasVarReference(valueFormat);

            // 展示已持久化的值（按格式渲染）
            valueBlock.Text = FormatDashValue(displayItem.Value, valueFormat);

            var itemId = displayItem.Id;

            // 订阅中央轮询服务的数据更新事件
            Action<string, string> handler = (updatedId, value) =>
            {
                if (!hasVarRef && updatedId != itemId) return;
                Dispatcher.Invoke(() =>
                {
                    // 事件触发前各数据项 Value 已更新，直接按当前值重算格式文本
                    valueBlock.Text = FormatDashValue(displayItem.Value, valueFormat);
                });
            };
            Services.DataPollingService.Instance.DataUpdated += handler;

            // 控件卸载时取消订阅，避免重复订阅与内存泄漏（RenderPanels 会重建 UI）
            valueBlock.Unloaded += (s, e) =>
            {
                Services.DataPollingService.Instance.DataUpdated -= handler;
            };
        }

        #endregion

        #region 数据项配置对话框

        private List<DataDashboardItem>? ShowAddDashboardItemDialog(DataDashboardItem? editItem = null, Models.DataTemplate? marketTpl = null)
        {
            var app = (App)Application.Current;
            // 本地模板（内置 + 用户自建）；市场模板独立在「数据模板市场」页签展示，不混入本地列表
            var templates = new List<Models.DataTemplate>(DataTemplateManager.Load().Templates);
            var mktTpl = marketTpl; // 市场注入模板（编辑市场项时也会重建注入），Id 为后端 encrypt2 密文

            var dialog = new Window
            {
                Title = editItem != null ? Framework.Lang.T("nativePanel.editDataItem") : Framework.Lang.T("nativePanel.addDataItem"),
                Width = 800,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = Window.GetWindow(this),
                Background = (Brush)FindResource("BrushDialogBG"),
                Foreground = (Brush)FindResource("BrushTextMain"),
                ResizeMode = ResizeMode.NoResize
            };
            dialog.SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(dialog, App.IsCurrentThemeLight());

            var labelBrush = (Brush)FindResource("BrushTextSec");
            var textBoxStyle = (Style)FindResource("GlobalTextBoxStyle");
            var comboStyle = (Style)FindResource("GlobalComboBoxStyle");
            var primaryBtnStyle = (Style)FindResource("PrimaryButtonStyle");
            var standardBtnStyle = (Style)FindResource("StandardButtonStyle");

            // ===== 根布局：左右分栏（左=名称/来源/公共，右=数据点位列表），与模板编辑器一致 =====
            var rootPanel = new StackPanel { Margin = new Thickness(20) };
            var bodyGrid = new Grid();
            bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var leftStack = new StackPanel();
            var rightStack = new StackPanel();
            Grid.SetColumn(leftStack, 0);
            Grid.SetColumn(rightStack, 2);
            bodyGrid.Children.Add(leftStack);
            bodyGrid.Children.Add(rightStack);
            rootPanel.Children.Add(bodyGrid);

            // 名称框（各页签共用）：左栏顶部，供 ApplyTemplate 预填使用
            var nameBox = new TextBox { Style = textBoxStyle, Margin = new Thickness(0, 0, 0, 12) };
            leftStack.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("nativePanel.dataItemName"),
                Foreground = labelBrush,
                Margin = new Thickness(0, 0, 0, 4)
            });
            leftStack.Children.Add(nameBox);

            // ===== 顶部页签：新建（无模板自定义） / 数据模板 / 数据模板市场 / 我的数据看板 =====
            var tabRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            var tabNew = new Button { Content = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.new") }, Style = primaryBtnStyle, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand };
            var tabTpl = new Button { Content = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.dataTemplates") }, Style = standardBtnStyle, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand };
            var tabMkt = new Button { Content = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("market.dataTemplateMarket") }, Style = standardBtnStyle, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand };
            var tabPick = new Button { Content = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.myDataDashboard") }, Style = standardBtnStyle, Padding = new Thickness(14, 6, 14, 6), Cursor = Cursors.Hand };
            tabRow.Children.Add(tabNew);
            tabRow.Children.Add(tabTpl);
            tabRow.Children.Add(tabMkt);
            tabRow.Children.Add(tabPick);
            // 页签行横跨整窗宽度（放在分栏之上），避免左栏窄时第四个页签被裁切
            rootPanel.Children.Insert(0, tabRow);

            // 模板/市场页签只读提示：引用了哪个模板、共几个点位、去哪改（编辑模板来源看板时让用户看到已读取的设置）
            var tplRefHint = new Emoji.Wpf.TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10),
                Visibility = Visibility.Collapsed
            };
            tplRefHint.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "BrushTextSec");
            tplRefHint.SetResourceReference(System.Windows.Controls.TextBlock.FontSizeProperty, "FontSizeSmall");
            leftStack.Children.Add(tplRefHint);

            // ===== 页签：数据模板（模板驱动，URL/选择器/间隔由模板提供） =====
            var tplPanel = new StackPanel();

            tplPanel.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("common.dataTemplates"),
                Foreground = labelBrush,
                Margin = new Thickness(0, 0, 0, 4)
            });
            var templateCombo = new ComboBox { Style = comboStyle, Margin = new Thickness(0, 0, 0, 12), IsEditable = false };
            foreach (var t in templates)
                templateCombo.Items.Add(new ComboBoxItem { Content = new Emoji.Wpf.TextBlock { Text = string.IsNullOrEmpty(t.DisplayTag) ? t.Name : $"{t.Name}  [{t.DisplayTag}]" }, Tag = t.Id, ToolTip = t.Description });
            if (templates.Count > 0)
            {
                templateCombo.SelectedIndex = 0;
            }
            else
            {
                templateCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("nativePanel.noDataTemplates"), IsEnabled = false });
            }
            tplPanel.Children.Add(templateCombo);

            // URL 占位符（如 {owner}/{repo}）参数输入区：按选中模板的目标网址动态重建
            var tplPlaceholderPanel = new StackPanel();
            var tplPlaceholderBoxes = new Dictionary<string, TextBox>(StringComparer.OrdinalIgnoreCase);
            void RebuildPlaceholderInputs(Models.DataTemplate? t, StackPanel panel, Dictionary<string, TextBox> boxes)
            {
                panel.Children.Clear();
                boxes.Clear();
                if (t == null) return;
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(t.TargetUrl ?? "", @"\{([^/{}]+)\}"))
                {
                    var p = m.Groups[1].Value;
                    if (boxes.ContainsKey(p)) continue;
                    panel.Children.Add(new Emoji.Wpf.TextBlock
                    {
                        Text = Framework.Lang.TF("nativePanel.parameter", p),
                        Foreground = labelBrush,
                        Margin = new Thickness(0, 0, 0, 4)
                    });
                    var box = new TextBox { Style = textBoxStyle, Margin = new Thickness(0, 0, 0, 12) };
                    panel.Children.Add(box);
                    boxes[p] = box;
                }
            }
            tplPanel.Children.Add(tplPlaceholderPanel);

            leftStack.Children.Add(tplPanel);

            // ===== 页签：数据模板市场（市场注入模板独立展示，不与本地模板混排） =====
            var mktPanel = new StackPanel();

            mktPanel.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("market.marketTemplate"),
                Foreground = labelBrush,
                Margin = new Thickness(0, 0, 0, 4)
            });
            var mktCombo = new ComboBox { Style = comboStyle, Margin = new Thickness(0, 0, 0, 12), IsEditable = false };
            if (mktTpl != null)
            {
                mktCombo.Items.Add(new ComboBoxItem { Content = new Emoji.Wpf.TextBlock { Text = string.IsNullOrEmpty(mktTpl.Category) ? mktTpl.Name : $"{mktTpl.Name}  [{mktTpl.Category}]" }, Tag = mktTpl.Id, ToolTip = mktTpl.Description });
                mktCombo.SelectedIndex = 0;
            }
            else
            {
                mktCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("nativePanel.noMarketTemplates"), IsEnabled = false });
            }
            mktPanel.Children.Add(mktCombo);

            // URL 占位符参数输入区（市场模板）
            var mktPlaceholderPanel = new StackPanel();
            var mktPlaceholderBoxes = new Dictionary<string, TextBox>(StringComparer.OrdinalIgnoreCase);
            mktPanel.Children.Add(mktPlaceholderPanel);

            // 无市场模板时：引导去市场页选择添加
            Emoji.Wpf.TextBlock? mktHintText = null;
            Button? openMarketBtn = null;
            if (mktTpl == null)
            {
                mktHintText = new Emoji.Wpf.TextBlock
                {
                    Text = Framework.Lang.T("nativePanel.pickATemplateOn"),
                    Foreground = labelBrush,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 12)
                };
                mktPanel.Children.Add(mktHintText);
                openMarketBtn = new Button { Content = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("market.dataTemplateMarket") }, Style = standardBtnStyle, Padding = new Thickness(14, 6, 14, 6), Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left };
                openMarketBtn.Click += (s, e) => Windows.MarketWindow.Open("/data-template-market", Framework.Lang.T("market.dataTemplateMarket"));
                mktPanel.Children.Add(openMarketBtn);
            }

            leftStack.Children.Add(mktPanel);

            // ===== 页签：新建（无模板，手动配置选择器或 API 请求） =====
            var newPanel = new StackPanel();
            var customPanel = newPanel; // 自定义字段直接放在新建页签内

            customPanel.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("settings.fetchMethod"),
                Foreground = labelBrush,
                Margin = new Thickness(0, 0, 0, 4)
            });
            var modeCombo = new ComboBox { Style = comboStyle, Margin = new Thickness(0, 0, 0, 12), IsEditable = false };
            modeCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("settings.pageSelector"), Tag = "SEL" });
            modeCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("common.apiRequest"), Tag = "API" });
            modeCombo.SelectedIndex = 0;
            customPanel.Children.Add(modeCombo);

            var urlLabel = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("common.url"),
                Foreground = labelBrush,
                Margin = new Thickness(0, 0, 0, 4)
            };
            customPanel.Children.Add(urlLabel);
            var urlBox = new TextBox { Style = textBoxStyle, Margin = new Thickness(0, 0, 0, 12) };
            customPanel.Children.Add(urlBox);

            var selTypeLabel = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("settings.selectorType"),
                Foreground = labelBrush,
                Margin = new Thickness(0, 0, 0, 4)
            };
            customPanel.Children.Add(selTypeLabel);
            var selTypeCombo = new ComboBox { Style = comboStyle, Margin = new Thickness(0, 0, 0, 12), IsEditable = false };
            selTypeCombo.Items.Add(new ComboBoxItem { Content = "XPath", Tag = "xpath" });
            selTypeCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("settings.cssSelector"), Tag = "css" });
            selTypeCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("settings.regularExpression"), Tag = "regex" });
            selTypeCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("settings.jsScript"), Tag = "js" });
            selTypeCombo.SelectedIndex = 0;
            customPanel.Children.Add(selTypeCombo);

            var selectorLabel = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("settings.selectorContent"),
                Foreground = labelBrush,
                Margin = new Thickness(0, 0, 0, 4)
            };
            customPanel.Children.Add(selectorLabel);
            var selectorBox = new TextBox { Style = textBoxStyle, Margin = new Thickness(0, 0, 0, 12), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            customPanel.Children.Add(selectorBox);

            var methodLabel = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("settings.requestMethod"),
                Foreground = labelBrush,
                Margin = new Thickness(0, 0, 0, 4)
            };
            customPanel.Children.Add(methodLabel);
            var methodCombo = new ComboBox { Style = comboStyle, Margin = new Thickness(0, 0, 0, 12), IsEditable = false };
            methodCombo.Items.Add(new ComboBoxItem { Content = "GET", Tag = "GET" });
            methodCombo.Items.Add(new ComboBoxItem { Content = "POST", Tag = "POST" });
            methodCombo.SelectedIndex = 0;
            customPanel.Children.Add(methodCombo);

            var postBodyLabel = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("settings.postBody"),
                Foreground = labelBrush,
                Margin = new Thickness(0, 0, 0, 4)
            };
            customPanel.Children.Add(postBodyLabel);
            var postBodyBox = new TextBox { Style = textBoxStyle, Margin = new Thickness(0, 0, 0, 12), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            customPanel.Children.Add(postBodyBox);

            // 提取类型：JSON 路径 / 正则（API 模式）
            var extractTypeLabel = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("nativePanel.apiExtractType"),
                Foreground = labelBrush,
                Margin = new Thickness(0, 0, 0, 4)
            };
            customPanel.Children.Add(extractTypeLabel);
            var extractTypeCombo = new ComboBox { Style = comboStyle, Margin = new Thickness(0, 0, 0, 12), IsEditable = false };
            extractTypeCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("nativePanel.apiExtractJson"), Tag = "json" });
            extractTypeCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("settings.regularExpression"), Tag = "regex" });
            extractTypeCombo.SelectedIndex = 0;
            customPanel.Children.Add(extractTypeCombo);

            // API 响应提取多数据点：每点 = 变量名 + 数据路径/正则（至少 1 个，可增删）
            var apiPointsLabel = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("nativePanel.apiExtractPoints"),
                Foreground = labelBrush,
                Margin = new Thickness(0, 0, 0, 4)
            };
            customPanel.Children.Add(apiPointsLabel);
            var apiEntriesPanel = new StackPanel();
            var apiEntries = new List<(TextBox Var, TextBox Path, Button Remove, Grid Row)>();
            void RefreshApiEntryState()
            {
                foreach (var en in apiEntries) en.Remove.IsEnabled = apiEntries.Count > 1;
            }
            void AddApiEntry(string? v, string? p)
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var varBox = new TextBox { Style = textBoxStyle, Text = v ?? "" };
                Grid.SetColumn(varBox, 0);
                var pathBox = new TextBox { Style = textBoxStyle, Text = p ?? "" };
                Grid.SetColumn(pathBox, 2);
                var rm = new Button { Content = Framework.Lang.T("common.delete"), Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(6, 0, 0, 0) };
                rm.SetResourceReference(StyleProperty, "GhostButtonStyle");
                Grid.SetColumn(rm, 3);
                row.Children.Add(varBox);
                row.Children.Add(pathBox);
                row.Children.Add(rm);
                var entry = (Var: varBox, Path: pathBox, Remove: rm, Row: row);
                rm.Click += (s, e) =>
                {
                    if (apiEntries.Count <= 1) return;
                    apiEntries.Remove(entry);
                    apiEntriesPanel.Children.Remove(row);
                    RefreshApiEntryState();
                };
                apiEntries.Add(entry);
                apiEntriesPanel.Children.Add(row);
                RefreshApiEntryState();
            }
            void ResetApiEntries()
            {
                apiEntries.Clear();
                apiEntriesPanel.Children.Clear();
            }
            // 表头：变量名 | 数据路径/正则
            var apiHead = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            apiHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            apiHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            apiHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
            apiHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var apiHeadVar = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("settings.variableNameHint"), Foreground = labelBrush, TextWrapping = TextWrapping.Wrap };
            apiHeadVar.SetResourceReference(System.Windows.Controls.TextBlock.FontSizeProperty, "FontSizeSmall");
            Grid.SetColumn(apiHeadVar, 0);
            var apiHeadPath = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.apiExtractPathHint"), Foreground = labelBrush, TextWrapping = TextWrapping.Wrap };
            apiHeadPath.SetResourceReference(System.Windows.Controls.TextBlock.FontSizeProperty, "FontSizeSmall");
            Grid.SetColumn(apiHeadPath, 2);
            apiHead.Children.Add(apiHeadVar);
            apiHead.Children.Add(apiHeadPath);
            customPanel.Children.Add(apiHead);
            AddApiEntry(null, null);
            var apiPointsScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 200, Content = apiEntriesPanel, Margin = new Thickness(0, 0, 0, 6) };
            customPanel.Children.Add(apiPointsScroll);
            var addApiPointBtn = new Button { Content = Framework.Lang.T("data.addDataPoint"), Padding = new Thickness(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12) };
            addApiPointBtn.SetResourceReference(StyleProperty, "StandardButtonStyle");
            addApiPointBtn.Click += (s, e) => AddApiEntry(null, null);
            customPanel.Children.Add(addApiPointBtn);

            var intervalLabel = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("settings.refreshIntervalSeconds"),
                Foreground = labelBrush,
                Margin = new Thickness(0, 0, 0, 4)
            };
            customPanel.Children.Add(intervalLabel);
            var intervalBox = new TextBox { Style = textBoxStyle, Text = "60", Margin = new Thickness(0, 0, 0, 12) };
            customPanel.Children.Add(intervalBox);

            // ===== 公共区（新建/模板页签共用）：所属团队 / 变量名 / 浏览器 / Profile =====
            var commonPanel = new StackPanel();

            // 数据点位多条目区（新建-选择器 / 模板 / 市场 可见；模板与市场只读）。提前声明供显隐联动引用
            var pointsLabel = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("data.dataPoints"),
                Foreground = labelBrush,
                Margin = new Thickness(0, 0, 0, 4)
            };
            var pointsPanel = new DataPointEntriesPanel { Margin = new Thickness(0, 0, 0, 12), Width = 380 };
            // 同作用域内已被占用的变量名（排除被编辑整组）：自动命名 varN 时避让，点确定时填充
            var scopeUsedVarKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            pointsPanel.ReservedVarNames = scopeUsedVarKeys;
            // 引用页签面板提前声明（供 SyncCustomVisibility 显隐联动在首次调用时引用）
            var refPanel = new StackPanel();

            // 所属团队（个人 + 团队列表，异步加载；决定变量名唯一性作用域）
            commonPanel.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("common.affiliatedTeam"),
                Foreground = labelBrush,
                Margin = new Thickness(0, 0, 0, 4)
            });
            var teamCombo = new ComboBox { Style = comboStyle, Margin = new Thickness(0, 0, 0, 12), IsEditable = false };
            teamCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("common.personal"), Tag = (string?)null });
            teamCombo.SelectedIndex = 0;
            commonPanel.Children.Add(teamCombo);
            string? pendingTeamId = null; // 模板切换时待恢复的团队选中
            _ = Task.Run(async () =>
            {
                try
                {
                    var teams = await Services.TeamService.Instance.ListTeamsAsync();
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (teamCombo.Items.Count > 1) return; // 已加载过，避免重复
                        if (teams != null)
                        {
                            foreach (var t in teams)
                                teamCombo.Items.Add(new ComboBoxItem { Content = t.Name, Tag = t.Id });
                        }
                        if (pendingTeamId != null)
                        {
                            for (int i = 1; i < teamCombo.Items.Count; i++)
                            {
                                if ((teamCombo.Items[i] as ComboBoxItem)?.Tag as string == pendingTeamId)
                                { teamCombo.SelectedIndex = i; break; }
                            }
                        }
                    });
                }
                catch { }
            });

            var varKeyLabel = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("settings.variableNameHint"),
                Foreground = labelBrush,
                Margin = new Thickness(0, 0, 0, 4)
            };
            commonPanel.Children.Add(varKeyLabel);
            var varKeyBox = new TextBox { Style = textBoxStyle, Margin = new Thickness(0, 0, 0, 12) };
            commonPanel.Children.Add(varKeyBox);

            // 浏览器 / Profile（联动）
            var browsers = app.ProgramRegistry.Browsers;
            var browserLabel = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("common.browser"),
                Foreground = labelBrush,
                Margin = new Thickness(0, 0, 0, 4)
            };
            commonPanel.Children.Add(browserLabel);
            var browserCombo = new ComboBox { Style = comboStyle, Margin = new Thickness(0, 0, 0, 12), IsEditable = false };
            browserCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("common.defaultBrowser"), Tag = (string?)null });
            foreach (var b in browsers)
                browserCombo.Items.Add(new ComboBoxItem { Content = b.Name, Tag = b.Id });
            browserCombo.SelectedIndex = 0;
            commonPanel.Children.Add(browserCombo);

            var profileLabel = new Emoji.Wpf.TextBlock
            {
                Text = "Profile",
                Foreground = labelBrush,
                Margin = new Thickness(0, 0, 0, 4)
            };
            commonPanel.Children.Add(profileLabel);
            var profileCombo = new ComboBox { Style = comboStyle, Margin = new Thickness(0, 0, 0, 12), IsEditable = false };
            commonPanel.Children.Add(profileCombo);

            Action refreshProfiles = () =>
            {
                profileCombo.Items.Clear();
                if (browserCombo.SelectedItem is ComboBoxItem selectedBrowserItem && selectedBrowserItem.Tag is string browserId)
                {
                    var browser = browsers.FirstOrDefault(b => b.Id == browserId);
                    if (browser != null)
                    {
                        foreach (var p in browser.Profiles)
                            profileCombo.Items.Add(new ComboBoxItem { Content = p.Name, Tag = p.Id });
                        if (profileCombo.Items.Count > 0)
                            profileCombo.SelectedIndex = 0;
                    }
                }
            };
            browserCombo.SelectionChanged += (s, e) => refreshProfiles();

            // 选中模板时预填名称、模板归属团队与模板默认浏览器/Profile
            void ApplyTemplateCore(Models.DataTemplate tpl, StackPanel phPanel, Dictionary<string, TextBox> phBoxes)
            {
                nameBox.Text = tpl.Name;
                // 预填模板归属团队（列表未加载完时暂存，加载完成后自动恢复）
                pendingTeamId = tpl.TeamId;
                teamCombo.SelectedIndex = 0;
                for (int i = 1; i < teamCombo.Items.Count; i++)
                {
                    if ((teamCombo.Items[i] as ComboBoxItem)?.Tag as string == tpl.TeamId)
                    { teamCombo.SelectedIndex = i; break; }
                }
                // 浏览器/Profile 不由模板指定：创建模板时不可选，仅在“用模板建数据项”时由用户自行选择，故此处不预填
                // 按模板目标网址重建占位符参数输入框
                RebuildPlaceholderInputs(tpl, phPanel, phBoxes);
                // 模板点位只读预填（模板来源看板点位不可改，见产品文档 §5.6 第 4 条）
                pointsPanel.SetPoints(tpl.EffectiveSelectors);
                // 只读提示：显示引用模板名与点位数，让用户确认已读取的设置
                tplRefHint.Text = Framework.Lang.TF("nativePanel.dashboardTplRefHint", tpl.Name, tpl.EffectiveSelectors?.Count ?? 0);
            }
            void ApplyTemplate()
            {
                if (templateCombo.SelectedItem is not ComboBoxItem ci || ci.Tag is not string tplId) return;
                var tpl = templates.FirstOrDefault(t => t.Id == tplId);
                if (tpl == null) return;
                ApplyTemplateCore(tpl, tplPlaceholderPanel, tplPlaceholderBoxes);
            }
            void ApplyMarketTemplate()
            {
                if (mktTpl == null) return;
                ApplyTemplateCore(mktTpl, mktPlaceholderPanel, mktPlaceholderBoxes);
            }
            templateCombo.SelectionChanged += (s, e) => ApplyTemplate();
            mktCombo.SelectionChanged += (s, e) => ApplyMarketTemplate();
            modeCombo.SelectionChanged += (s, e) => SyncCustomVisibility();
            methodCombo.SelectionChanged += (s, e) => SyncCustomVisibility();

            // 页签/获取方式切换时同步各输入区显隐（SEL 多点用点位区；API 用单字段；模板/市场点位只读）
            void SyncCustomVisibility()
            {
                bool isNew = newPanel.Visibility == Visibility.Visible;
                bool isApi = isNew && (modeCombo.SelectedItem as ComboBoxItem)?.Tag as string == "API";
                bool isPost = (methodCombo.SelectedItem as ComboBoxItem)?.Tag as string == "POST";
                bool isPick = refPanel.Visibility == Visibility.Visible;
                // 选择器类型/内容始终进点位区（单字段区废弃）
                selTypeLabel.Visibility = selTypeCombo.Visibility = selectorLabel.Visibility = selectorBox.Visibility = Visibility.Collapsed;
                // 网址/间隔/变量名：仅 API 单字段模式或引用模式需要
                urlLabel.Visibility = urlBox.Visibility = intervalLabel.Visibility = intervalBox.Visibility = isApi ? Visibility.Visible : Visibility.Collapsed;
                varKeyLabel.Visibility = varKeyBox.Visibility = isPick ? Visibility.Visible : Visibility.Collapsed;
                methodLabel.Visibility = methodCombo.Visibility = isApi ? Visibility.Visible : Visibility.Collapsed;
                postBodyLabel.Visibility = postBodyBox.Visibility = isApi && isPost ? Visibility.Visible : Visibility.Collapsed;
                // API 提取类型 + 多提取点区仅 API 模式可见
                extractTypeLabel.Visibility = extractTypeCombo.Visibility = apiPointsLabel.Visibility = apiPointsScroll.Visibility = addApiPointBtn.Visibility = isApi ? Visibility.Visible : Visibility.Collapsed;
                browserLabel.Visibility = browserCombo.Visibility = isApi ? Visibility.Collapsed : Visibility.Visible;
                profileLabel.Visibility = profileCombo.Visibility = isApi ? Visibility.Collapsed : Visibility.Visible;
                // 点位区：仅自定义（新建-SEL）页签显示且可编辑；模板/市场不显示点位（仅显示选中模板），API/引用无点位
                bool showPoints = isNew && !isApi;
                pointsLabel.Visibility = pointsPanel.Visibility = showPoints ? Visibility.Visible : Visibility.Collapsed;
                pointsPanel.ReadOnly = false;
                // 模板/市场页签显示只读引用提示
                bool tplOrMkt = tplPanel.Visibility == Visibility.Visible || mktPanel.Visibility == Visibility.Visible;
                tplRefHint.Visibility = tplOrMkt ? Visibility.Visible : Visibility.Collapsed;
            }
            SyncCustomVisibility();

            leftStack.Children.Add(newPanel);
            rightStack.Children.Add(pointsLabel);
            rightStack.Children.Add(pointsPanel);
            leftStack.Children.Add(commonPanel);

            // ===== 页签：我的数据看板（引用式，仅展示运行中数据） =====
            // refPanel 已提前声明

            // 后台数据 = 当前运行中的数据卡片（轮询实例：面板项 + 后台项，按身份去重）+ 变量集，编辑时排除自身
            var bgSources = Services.DataPollingService.Instance.GetAllItems()
                .Where(d => !string.IsNullOrEmpty(d.VarKey))
                .Where(d => editItem == null || d.Id != editItem.Id)
                .Concat(Services.VariableSetService.Instance.GetItems()
                    .Where(d => editItem == null || d.Id != editItem.Id))
                .ToList();

            refPanel.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("nativePanel.pleaseSelectARunning"),
                Foreground = labelBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });

            refPanel.Children.Add(new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("nativePanel.chooseFromBackgroundData"),
                Foreground = labelBrush,
                Margin = new Thickness(0, 0, 0, 4)
            });
            var bgCombo = new ComboBox { Style = comboStyle, Margin = new Thickness(0, 0, 0, 12), IsEditable = false };
            if (bgSources.Count == 0)
            {
                bgCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("nativePanel.noRunningDataItems"), IsEnabled = false });
            }
            else
            {
                foreach (var d in bgSources)
                    bgCombo.Items.Add(new ComboBoxItem { Content = new Emoji.Wpf.TextBlock { Text = $"{d.Label}（{d.VarKey}）" }, Tag = d });
            }
            refPanel.Children.Add(bgCombo);

            leftStack.Children.Add(refPanel);

            // 页签切换：new=新建（自定义） / tpl=数据模板 / mkt=数据模板市场 / pick=我的数据看板
            void SwitchTab(string tab)
            {
                tabNew.Style = tab == "new" ? primaryBtnStyle : standardBtnStyle;
                tabTpl.Style = tab == "tpl" ? primaryBtnStyle : standardBtnStyle;
                tabMkt.Style = tab == "mkt" ? primaryBtnStyle : standardBtnStyle;
                tabPick.Style = tab == "pick" ? primaryBtnStyle : standardBtnStyle;
                newPanel.Visibility = tab == "new" ? Visibility.Visible : Visibility.Collapsed;
                tplPanel.Visibility = tab == "tpl" ? Visibility.Visible : Visibility.Collapsed;
                mktPanel.Visibility = tab == "mkt" ? Visibility.Visible : Visibility.Collapsed;
                refPanel.Visibility = tab == "pick" ? Visibility.Visible : Visibility.Collapsed;
                commonPanel.Visibility = tab == "pick" ? Visibility.Collapsed : Visibility.Visible;
                SyncCustomVisibility();
            }
            tabNew.Click += (s, e) => SwitchTab("new");
            tabTpl.Click += (s, e) =>
            {
                // 进入模板页签时若名称仍为空，则按模板默认值预填（名称/团队/浏览器）
                if (string.IsNullOrWhiteSpace(nameBox.Text)) ApplyTemplate();
                SwitchTab("tpl");
            };
            tabMkt.Click += (s, e) =>
            {
                // 进入市场页签时若名称仍为空，则按市场模板默认值预填
                if (string.IsNullOrWhiteSpace(nameBox.Text) && mktTpl != null) ApplyMarketTemplate();
                SwitchTab("mkt");
            };
            tabPick.Click += (s, e) => SwitchTab("pick");

            // 初始页签与预填：添加时默认「新建」；编辑时按项类型进入对应页签
            if (editItem == null)
            {
                if (mktTpl != null)
                {
                    // 市场模板注入：直接进入「数据模板市场」页签并预选注入模板（预填名称/团队/浏览器/占位符参数）
                    ApplyMarketTemplate();
                    SwitchTab("mkt");
                }
                else
                {
                    SwitchTab("new");
                }
            }
            else
            {
                nameBox.Text = editItem.Label ?? "";
                bool isRef = !string.IsNullOrEmpty(editItem.RefVarKey);
                if (isRef)
                {
                    // 引用项：进入「我的数据看板」页签并恢复已选引用源
                    SwitchTab("pick");
                    for (int i = 0; i < bgCombo.Items.Count; i++)
                    {
                        if (bgCombo.Items[i] is ComboBoxItem ci && ci.Tag is DataDashboardItem d
                            && string.Equals(d.VarKey, editItem.RefVarKey, StringComparison.OrdinalIgnoreCase))
                        { bgCombo.SelectedIndex = i; break; }
                    }
                }
                else if (!string.IsNullOrEmpty(editItem.TemplateId))
                {
                    if (templates.Any(t => t.Id == editItem.TemplateId))
                    {
                        // 本地模板项：进入「数据模板」页签并恢复模板选中与变量名
                        SwitchTab("tpl");
                        for (int i = 0; i < templateCombo.Items.Count; i++)
                        {
                            if (templateCombo.Items[i] is ComboBoxItem ci && ci.Tag is string tid && tid == editItem.TemplateId)
                            { templateCombo.SelectedIndex = i; break; }
                        }
                    }
                    else
                    {
                        // 市场项（Id 为 encrypt2 密文）或模板已缺失：进入「数据模板市场」页签，
                        // 以数据项当前配置重建市场模板，避免保存时配置被覆盖丢失
                        mktTpl = new Models.DataTemplate
                        {
                            Id = editItem.TemplateId,
                            Name = editItem.Label ?? "",
                            TargetUrl = editItem.TargetUrl ?? "",
                            Selector = editItem.Selector ?? "",
                            SelectorType = editItem.SelectorType ?? "",
                            RefreshIntervalSeconds = editItem.RefreshIntervalSeconds,
                            TeamId = editItem.TeamId
                        };
                        mktCombo.Items.Clear();
                        mktCombo.Items.Add(new ComboBoxItem { Content = new Emoji.Wpf.TextBlock { Text = mktTpl.Name }, Tag = mktTpl.Id });
                        mktCombo.SelectedIndex = 0;
                        if (mktHintText != null) mktHintText.Visibility = Visibility.Collapsed;
                        if (openMarketBtn != null) openMarketBtn.Visibility = Visibility.Collapsed;
                        ApplyMarketTemplate();
                        SwitchTab("mkt");
                    }
                    varKeyBox.Text = editItem.VarKey ?? "";
                }
                else
                {
                    // 无模板自定义项：进入「新建」页签；SEL 恢复整组点位，API 恢复单字段配置
                    SwitchTab("new");
                    bool isApi = !string.IsNullOrEmpty(editItem.ApiMethod);
                    modeCombo.SelectedIndex = isApi ? 1 : 0;
                    methodCombo.SelectedIndex = string.Equals(editItem.ApiMethod, "POST", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                    postBodyBox.Text = editItem.ApiBody ?? "";
                    urlBox.Text = editItem.TargetUrl ?? "";
                    intervalBox.Text = editItem.RefreshIntervalSeconds > 0 ? editItem.RefreshIntervalSeconds.ToString() : "60";
                    varKeyBox.Text = editItem.VarKey ?? "";
                    if (isApi)
                    {
                        // 提取类型回显（空/未知=json，兼容老数据）
                        extractTypeCombo.SelectedIndex = string.Equals(editItem.ApiExtractType, "regex", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                        // 整组提取点回显：同组 API 项；无组则仅自身
                        var apiGroup = string.IsNullOrEmpty(editItem.DashboardGroupId)
                            ? new List<DataDashboardItem> { editItem }
                            : Services.DataPollingService.Instance.GetAllItems()
                                .Where(d => d.DashboardGroupId == editItem.DashboardGroupId && !string.IsNullOrEmpty(d.ApiMethod))
                                .ToList();
                        if (apiGroup.Count == 0) apiGroup = new List<DataDashboardItem> { editItem };
                        ResetApiEntries();
                        foreach (var d in apiGroup) AddApiEntry(d.VarKey, d.ResponseExtract);
                    }
                    if (!isApi)
                    {
                        // 整组编辑：载入同 DashboardGroupId 的全部点位（无分组则仅自身单点）
                        var groupItems = string.IsNullOrEmpty(editItem.DashboardGroupId)
                            ? new List<DataDashboardItem> { editItem }
                            : Services.DataPollingService.Instance.GetAllItems()
                                .Where(d => d.DashboardGroupId == editItem.DashboardGroupId
                                    && string.IsNullOrEmpty(d.RefVarKey) && string.IsNullOrEmpty(d.ApiMethod))
                                .ToList();
                        if (groupItems.Count == 0) groupItems = new List<DataDashboardItem> { editItem };
                        pointsPanel.SetPoints(groupItems.Select(d => new Models.TemplateSelector
                        {
                            VarKey = d.VarKey,
                            TargetUrl = d.TargetUrl,
                            Selector = d.Selector,
                            SelectorType = d.SelectorType,
                            RefreshIntervalSeconds = d.RefreshIntervalSeconds,
                            ExtractRegex = d.ExtractRegex,
                            ExtractFormat = d.ExtractFormat
                        }).ToList());
                    }
                }
                // 编辑模式：看板来源已定，锁定四个来源页签（新建/数据模板/市场/我的看板）不允许切换
                tabNew.IsEnabled = tabTpl.IsEnabled = tabMkt.IsEnabled = tabPick.IsEnabled = false;
                // 模板选择联动会用模板名/模板团队覆盖，恢复数据项自身名称与团队
                if (!isRef)
                {
                    nameBox.Text = editItem.Label ?? "";
                    pendingTeamId = editItem.TeamId;
                    teamCombo.SelectedIndex = 0;
                    for (int i = 1; i < teamCombo.Items.Count; i++)
                    {
                        if ((teamCombo.Items[i] as ComboBoxItem)?.Tag as string == editItem.TeamId)
                        { teamCombo.SelectedIndex = i; break; }
                    }
                    if (!string.IsNullOrEmpty(editItem.BrowserId))
                    {
                        for (int i = 0; i < browserCombo.Items.Count; i++)
                        {
                            if (browserCombo.Items[i] is ComboBoxItem ci && ci.Tag is string bid && bid == editItem.BrowserId)
                            { browserCombo.SelectedIndex = i; break; }
                        }
                        refreshProfiles();
                        if (!string.IsNullOrEmpty(editItem.ProfileId))
                        {
                            for (int i = 0; i < profileCombo.Items.Count; i++)
                            {
                                if (profileCombo.Items[i] is ComboBoxItem ci && ci.Tag is string pid && pid == editItem.ProfileId)
                                { profileCombo.SelectedIndex = i; break; }
                            }
                        }
                    }
                }
            }

            // 选中引用源后预填名称
            bgCombo.SelectionChanged += (s, e) =>
            {
                if (bgCombo.SelectedItem is ComboBoxItem ci && ci.Tag is DataDashboardItem src
                    && string.IsNullOrWhiteSpace(nameBox.Text))
                    nameBox.Text = src.Label ?? "";
            };

            // ===== 按钮区域：左=帮助（打开在线帮助），右=取消/确定 =====
            var buttonPanel = new DockPanel { Margin = new Thickness(0, 8, 0, 0), LastChildFill = false };
            var helpBtn = new Button
            {
                Content = Framework.Lang.T("common.help"),
                Padding = new Thickness(12, 8, 12, 8)
            };
            helpBtn.SetResourceReference(StyleProperty, "GhostButtonStyle"); // 样式键走 SetResourceReference（门禁：禁裸 FindResource 字面量）
            helpBtn.Click += (s, e) =>
            {
                // 帮助文档按语言分流：中文站 / 国际站
                string helpUrl = Framework.Lang.Current.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
                    ? "https://sidedesk.bigjing.com/help/card-databoard"
                    : "https://sidedesktop.com/help/card-databoard";
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(helpUrl) { UseShellExecute = true }); } catch { }
            };
            DockPanel.SetDock(helpBtn, Dock.Left);
            buttonPanel.Children.Add(helpBtn);
            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(rightBtns, Dock.Right);
            buttonPanel.Children.Add(rightBtns);

            var cancelBtn = new Button
            {
                Content = Framework.Lang.T("common.cancel"),
                Style = (Style)FindResource("StandardButtonStyle"),
                Padding = new Thickness(20, 8, 20, 8),
                Margin = new Thickness(0, 0, 10, 0)
            };
            cancelBtn.Click += (s, e) =>
            {
                dialog.DialogResult = false;
                dialog.Close();
            };

            var confirmBtn = new Button
            {
                Content = Framework.Lang.T("common.ok"),
                Style = (Style)FindResource("PrimaryButtonStyle"),
                Padding = new Thickness(20, 8, 20, 8)
            };
            confirmBtn.Click += async (s, e) =>
            {
                bool isNewMode = newPanel.Visibility == Visibility.Visible;
                bool isTplMode = tplPanel.Visibility == Visibility.Visible;
                bool isMktMode = mktPanel.Visibility == Visibility.Visible;
                if (isNewMode || isTplMode || isMktMode)
                {
                    // 新建/数据模板/市场：名称 + 变量名（唯一性校验）；模板页签需选中模板，市场页签需有市场模板，新建页签需网址/选择器
                    if (isTplMode)
                    {
                        var tplId = (templateCombo.SelectedItem as ComboBoxItem)?.Tag as string;
                        if (tplId == null || templates.FirstOrDefault(t => t.Id == tplId) == null)
                        {
                            MessageBox.Show(Framework.Lang.T("settings.pleaseSelectAData"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                            return;
                        }
                    }
                    else if (isMktMode)
                    {
                        if (mktTpl == null)
                        {
                            MessageBox.Show(Framework.Lang.T("nativePanel.addTemplateFromMarketFirst"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                            return;
                        }
                    }
                    else
                    {
                        // 无模板自定义：API 模式校验顶层请求网址；SEL 模式的网址/选择器在下方点位循环逐点校验（顶层单字段区已废弃）
                        bool isApi = (modeCombo.SelectedItem as ComboBoxItem)?.Tag as string == "API";
                        if (isApi && string.IsNullOrWhiteSpace(urlBox.Text))
                        {
                            MessageBox.Show(Framework.Lang.T("settings.enterRequestUrl"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                            urlBox.Focus();
                            return;
                        }
                    }
                    if (string.IsNullOrWhiteSpace(nameBox.Text))
                    {
                        MessageBox.Show(Framework.Lang.T("nativePanel.pleaseEnterTheData"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                        nameBox.Focus();
                        return;
                    }
                    // 模板/市场页签：URL 占位符参数需全部填写
                    if (isTplMode || isMktMode)
                    {
                        var phBoxes = isMktMode ? mktPlaceholderBoxes : tplPlaceholderBoxes;
                        foreach (var kv in phBoxes)
                        {
                            if (string.IsNullOrWhiteSpace(kv.Value.Text))
                            {
                                MessageBox.Show(Framework.Lang.TF("nativePanel.pleaseEnterParameter", kv.Key), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                                kv.Value.Focus();
                                return;
                            }
                        }
                    }
                    var teamId = (teamCombo.SelectedItem as ComboBoxItem)?.Tag as string;
                    bool isNewApi = isNewMode && (modeCombo.SelectedItem as ComboBoxItem)?.Tag as string == "API";
                    // 被编辑整组：本地校验排除组内项；组内原有变量名在后端已登记（就是自己同步上去的），不再重复送后端校验
                    var excludeIds = new HashSet<string>(StringComparer.Ordinal);
                    var originalGroupVarKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (editItem != null)
                    {
                        excludeIds.Add(editItem.Id);
                        if (!string.IsNullOrEmpty(editItem.VarKey)) originalGroupVarKeys.Add(editItem.VarKey);
                        if (!string.IsNullOrEmpty(editItem.DashboardGroupId))
                        {
                            // 同一看板组可能在多个窗口/后台存在副本：按分组ID遍历配置全量排除（GetAllItems 按身份去重会漏副本）
                            void AddGroup(PanelItem panel)
                            {
                                if (panel.DashboardItems != null)
                                    foreach (var d in panel.DashboardItems)
                                        if (d.DashboardGroupId == editItem!.DashboardGroupId)
                                        {
                                            excludeIds.Add(d.Id);
                                            if (!string.IsNullOrEmpty(d.VarKey)) originalGroupVarKeys.Add(d.VarKey!);
                                        }
                                if (panel.ChildPanels != null)
                                    foreach (var c in panel.ChildPanels) AddGroup(c);
                            }
                            var appDlg = (App)Application.Current;
                            foreach (var win in appDlg.WindowConfigs.Windows)
                                foreach (var panel in win.Panels)
                                    AddGroup(panel);
                            foreach (var d in appDlg.WindowConfigs.BackgroundDashboardItems)
                                if (d.DashboardGroupId == editItem.DashboardGroupId)
                                {
                                    excludeIds.Add(d.Id);
                                    if (!string.IsNullOrEmpty(d.VarKey)) originalGroupVarKeys.Add(d.VarKey!);
                                }
                        }
                    }
                    // 收集同作用域其他数据项/变量集已占用的变量名：自动占位名（varN）撞名时静默改名，
                    // 避免用户从未手填过的子变量因自动命名重复而阻塞保存
                    scopeUsedVarKeys.Clear();
                    CollectVarKeysLocally(teamId, excludeIds, scopeUsedVarKeys);
                    pointsPanel.RenameCollidingAutoVarKeys(scopeUsedVarKeys);
                    if (isNewApi)
                    {
                        var takenApi = new HashSet<string>(scopeUsedVarKeys, StringComparer.OrdinalIgnoreCase);
                        foreach (var en in apiEntries)
                        {
                            var t = en.Var.Text.Trim();
                            if (t.Length > 0) takenApi.Add(t);
                        }
                        foreach (var en in apiEntries)
                        {
                            var t = en.Var.Text.Trim();
                            if (!DataPointEntriesPanel.IsAutoVarName(t) || !scopeUsedVarKeys.Contains(t)) continue;
                            var fresh = DataPointEntriesPanel.NextFreeVarName(takenApi);
                            en.Var.Text = fresh;
                            takenApi.Add(fresh);
                        }
                    }
                    // 收集待校验变量名：点位模式逐点取 VarKey；API 模式取公共变量名框
                    var varKeys = new List<string>();
                    if (!isNewApi)
                    {
                        foreach (var pt in pointsPanel.GetPoints())
                        {
                            if (string.IsNullOrWhiteSpace(pt.Selector))
                            {
                                MessageBox.Show(Framework.Lang.T("settings.pleaseEnterASelector"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                                return;
                            }
                            if (isNewMode && string.IsNullOrWhiteSpace(pt.TargetUrl))
                            {
                                MessageBox.Show(Framework.Lang.T("settings.enterRequestUrl"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                                return;
                            }
                            if (string.IsNullOrEmpty(pt.VarKey))
                            {
                                MessageBox.Show(Framework.Lang.T("settings.pleaseEnterAVariable"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                                return;
                            }
                            varKeys.Add(pt.VarKey);
                        }
                    }
                    else
                    {
                        // API 模式：逐提取点收集变量名（留空按序自动命名 var1/var2/…，避开同作用域已占用名）；路径留空=整个响应不校验
                        var usedApiVk = new HashSet<string>(scopeUsedVarKeys, StringComparer.OrdinalIgnoreCase);
                        foreach (var en in apiEntries)
                        {
                            var t = en.Var.Text.Trim();
                            if (t.Length > 0) usedApiVk.Add(t);
                        }
                        int nextApiVk = 1;
                        foreach (var en in apiEntries)
                        {
                            var vk = en.Var.Text.Trim();
                            if (vk.Length == 0)
                            {
                                while (usedApiVk.Contains("var" + nextApiVk)) nextApiVk++;
                                vk = "var" + nextApiVk;
                                usedApiVk.Add(vk);
                            }
                            varKeys.Add(vk);
                        }
                    }
                    // 组内变量名不可重复
                    var dupInGroup = varKeys.GroupBy(x => x, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1)?.Key;
                    if (dupInGroup != null)
                    {
                        MessageBox.Show(Framework.Lang.TF("settings.variableNameAlreadyExists", dupInGroup), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    // 变量名唯一性校验：本地（排除被编辑整组）+ 后端权威校验
                    var dupLocal = varKeys.FirstOrDefault(vk => IsVarKeyDuplicateLocally(vk, teamId, excludeIds));
                    if (dupLocal != null)
                    {
                        MessageBox.Show(Framework.Lang.TF("settings.variableNameAlreadyExists", dupLocal), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    confirmBtn.IsEnabled = false;
                    try
                    {
                        // 后端撞名时可静默改名的候选集：已占用名 + 本组当前全部变量名
                        var backendTaken = new HashSet<string>(scopeUsedVarKeys, StringComparer.OrdinalIgnoreCase);
                        foreach (var k in varKeys) backendTaken.Add(k);
                        foreach (var k in originalGroupVarKeys) backendTaken.Add(k);
                        for (int i = 0; i < varKeys.Count; i++)
                        {
                            var vk = varKeys[i];
                            // 被编辑组原有的变量名：服务端记录就是本组自己同步的，再问必然“撞自己”，跳过
                            if (originalGroupVarKeys.Contains(vk)) continue;
                            bool available = await Services.DataVariableService.Instance.CheckAsync(vk, teamId);
                            int guard = 0;
                            while (!available && DataPointEntriesPanel.IsAutoVarName(vk) && guard++ < 100)
                            {
                                // 自动占位名（varN）与远端撞名：静默换下一个空闲名并回写 UI/保存源，不阻塞用户
                                vk = DataPointEntriesPanel.NextFreeVarName(backendTaken);
                                backendTaken.Add(vk);
                                varKeys[i] = vk;
                                if (isNewApi) apiEntries[i].Var.Text = vk; else pointsPanel.SetVarKeyAt(i, vk);
                                available = await Services.DataVariableService.Instance.CheckAsync(vk, teamId);
                            }
                            if (!available)
                            {
                                MessageBox.Show(Framework.Lang.TF("settings.variableNameAlreadyExists", vk), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                                return;
                            }
                        }
                    }
                    finally { confirmBtn.IsEnabled = true; }
                }
                else
                {
                    // 选择：必须选中一个运行中的数据源
                    var srcBg = (bgCombo.SelectedItem as ComboBoxItem)?.Tag as DataDashboardItem;
                    if (srcBg == null)
                    {
                        MessageBox.Show(Framework.Lang.T("nativePanel.pleaseSelectAData"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    if (string.IsNullOrWhiteSpace(nameBox.Text))
                    {
                        MessageBox.Show(Framework.Lang.T("nativePanel.pleaseEnterTheData"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                        nameBox.Focus();
                        return;
                    }
                }
                dialog.DialogResult = true;
                dialog.Close();
            };

            rightBtns.Children.Add(cancelBtn);
            rightBtns.Children.Add(confirmBtn);
            rootPanel.Children.Add(buttonPanel);

            dialog.Content = rootPanel;

            // 显示对话框
            if (dialog.ShowDialog() == true)
            {
                var group = new List<DataDashboardItem>();
                // 分组ID：编辑沿用被编辑项的分组；新建新开一组
                string groupId = editItem != null && !string.IsNullOrEmpty(editItem.DashboardGroupId)
                    ? editItem.DashboardGroupId!
                    : Guid.NewGuid().ToString();
                var teamId = (teamCombo.SelectedItem as ComboBoxItem)?.Tag as string;
                var teamName = teamCombo.SelectedIndex > 0 ? (teamCombo.SelectedItem as ComboBoxItem)?.Content as string : null;
                var browserId = (browserCombo.SelectedItem as ComboBoxItem)?.Tag as string;
                var profileId = (profileCombo.SelectedItem as ComboBoxItem)?.Tag as string;
                // 编辑/覆盖时按 varKey 保留已抓到的现值（重建不丢值）；
                // 若该点配了提取正则，对缓存值重放一次提取——正则新增/修改后立即见效，不必等下次取数
                var oldValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (editItem != null)
                    foreach (var d in Services.DataPollingService.Instance.GetAllItems())
                        if ((d.Id == editItem.Id || d.DashboardGroupId == editItem.DashboardGroupId)
                            && !string.IsNullOrEmpty(d.VarKey) && !string.IsNullOrEmpty(d.Value))
                            oldValues[d.VarKey] = d.Value!;
                string KeepValue(string? vk, string? regex = null, string? format = null)
                {
                    if (vk == null || !oldValues.TryGetValue(vk, out var ov) || ov == "--") return "--";
                    if (string.IsNullOrEmpty(regex)) return ov;
                    // 缓存值多为未提取的原文（已提取过的值重放通常稳定）；未匹配返回空时回退旧值，下次取数再纠正
                    var nv = DataDashboardItem.ApplyValueExtract(ov, regex, format);
                    return string.IsNullOrEmpty(nv) ? ov : nv;
                }

                if (refPanel.Visibility == Visibility.Visible)
                {
                    // 引用式：仅展示同变量名运行中数据项的值，自身不参与轮询
                    var item = editItem ?? new DataDashboardItem();
                    item.Label = nameBox.Text.Trim();
                    var src = ((bgCombo.SelectedItem as ComboBoxItem)?.Tag as DataDashboardItem)!;
                    item.RefVarKey = src!.VarKey;
                    item.TemplateId = src.TemplateId;
                    item.TargetUrl = src.TargetUrl;
                    item.Selector = src.Selector;
                    item.SelectorType = src.SelectorType;
                    item.RefreshIntervalSeconds = src.RefreshIntervalSeconds;
                    item.BrowserId = src.BrowserId;
                    item.ProfileId = src.ProfileId;
                    item.VarKey = null;
                    item.TeamId = null;
                    item.TeamName = null;
                    item.Value = string.IsNullOrEmpty(src.Value) ? "--" : src.Value;
                    group.Add(item);
                }
                else if (tplPanel.Visibility == Visibility.Visible || mktPanel.Visibility == Visibility.Visible)
                {
                    // 模板/市场：点位只读来自模板，逐点落地为一组（共享分组ID + TemplateId 活链接）
                    bool isMkt = mktPanel.Visibility == Visibility.Visible;
                    var tpl = isMkt
                        ? mktTpl
                        : templates.FirstOrDefault(t => t.Id == ((templateCombo.SelectedItem as ComboBoxItem)?.Tag as string));
                    string Sub(string s)
                    {
                        foreach (var kv in (isMkt ? mktPlaceholderBoxes : tplPlaceholderBoxes))
                            s = s.Replace("{" + kv.Key + "}", kv.Value.Text.Trim());
                        return s;
                    }
                    var tplPoints = pointsPanel.GetPoints();
                    string tplName = nameBox.Text.Trim();
                    for (int i = 0; i < tplPoints.Count; i++)
                    {
                        var pt = tplPoints[i];
                        group.Add(new DataDashboardItem
                        {
                            DashboardGroupId = groupId,
                            TemplateId = tpl?.Id ?? "",
                            // 显示名=数据项名称（多点加序号）；变量名仅作技术标识不进标题
                            Label = tplPoints.Count == 1 ? tplName : $"{tplName} · {i + 1}",
                            VarKey = pt.VarKey,
                            TargetUrl = Sub(string.IsNullOrEmpty(pt.TargetUrl) ? (tpl?.TargetUrl ?? "") : pt.TargetUrl),
                            Selector = pt.Selector,
                            SelectorType = pt.SelectorType,
                            RefreshIntervalSeconds = pt.RefreshIntervalSeconds,
                            ExtractRegex = pt.ExtractRegex,
                            ExtractFormat = pt.ExtractFormat,
                            BrowserId = browserId,
                            ProfileId = profileId,
                            TeamId = teamId,
                            TeamName = teamName,
                            Value = KeepValue(pt.VarKey, pt.ExtractRegex, pt.ExtractFormat)
                        });
                    }
                }
                else if ((modeCombo.SelectedItem as ComboBoxItem)?.Tag as string == "API")
                {
                    // 新建-API：多提取点一组（同请求配置，每点一个变量名 + 数据路径/正则）；留空自动命名避开同作用域已占用名
                    string apiType = (extractTypeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "json";
                    int apiSecs = int.TryParse(intervalBox.Text.Trim(), out var secs) && secs >= 5 ? secs : 60;
                    var usedSaveVk = new HashSet<string>(scopeUsedVarKeys, StringComparer.OrdinalIgnoreCase);
                    foreach (var en in apiEntries)
                    {
                        var t = en.Var.Text.Trim();
                        if (t.Length > 0) usedSaveVk.Add(t);
                    }
                    int nextSaveVk = 1;
                    string apiName = nameBox.Text.Trim();
                    for (int i = 0; i < apiEntries.Count; i++)
                    {
                        var en = apiEntries[i];
                        var vk = en.Var.Text.Trim();
                        if (vk.Length == 0)
                        {
                            while (usedSaveVk.Contains("var" + nextSaveVk)) nextSaveVk++;
                            vk = "var" + nextSaveVk;
                            usedSaveVk.Add(vk);
                        }
                        // 编辑时首条沿用原项（保留 Id/现值），其余新建
                        var item = editItem != null && i == 0 ? editItem : new DataDashboardItem();
                        // 显示名=数据项名称（多提取点加序号）；变量名仅作技术标识不进标题
                        item.Label = apiEntries.Count == 1 ? apiName : $"{apiName} · {i + 1}";
                        item.DashboardGroupId = groupId;
                        item.TemplateId = "";
                        item.TargetUrl = urlBox.Text.Trim();
                        item.Selector = "";
                        item.SelectorType = "";
                        item.ApiMethod = (methodCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "GET";
                        item.ApiBody = postBodyBox.Text.Trim();
                        item.ResponseExtract = en.Path.Text.Trim();
                        item.ApiExtractType = apiType;
                        item.BrowserId = null;
                        item.ProfileId = null;
                        item.RefreshIntervalSeconds = apiSecs;
                        item.TeamId = teamId;
                        item.TeamName = teamName;
                        item.VarKey = vk;
                        item.RefVarKey = null;
                        item.Value = KeepValue(vk, item.ExtractRegex, item.ExtractFormat);
                        group.Add(item);
                    }
                }
                else
                {
                    // 新建-SEL：多点一组（自定义，可自由增删改点位）
                    var selPoints = pointsPanel.GetPoints();
                    string selName = nameBox.Text.Trim();
                    for (int i = 0; i < selPoints.Count; i++)
                    {
                        var pt = selPoints[i];
                        group.Add(new DataDashboardItem
                        {
                            DashboardGroupId = groupId,
                            TemplateId = "",
                            // 显示名=数据项名称（多点加序号）；变量名仅作技术标识不进标题
                            Label = selPoints.Count == 1 ? selName : $"{selName} · {i + 1}",
                            VarKey = pt.VarKey,
                            TargetUrl = pt.TargetUrl,
                            Selector = pt.Selector,
                            SelectorType = pt.SelectorType,
                            RefreshIntervalSeconds = pt.RefreshIntervalSeconds,
                            ExtractRegex = pt.ExtractRegex,
                            ExtractFormat = pt.ExtractFormat,
                            BrowserId = browserId,
                            ProfileId = profileId,
                            TeamId = teamId,
                            TeamName = teamName,
                            Value = KeepValue(pt.VarKey, pt.ExtractRegex, pt.ExtractFormat)
                        });
                    }
                }
                return group;
            }

            return null;
        }

        /// <summary>
        /// 变量名本地唯一性校验：跨所有窗口面板与后台数据项，同作用域（同为个人，或同一团队）内不能有同名变量。
        /// excludeItemId 用于编辑时排除数据项自身。
        /// </summary>
        private bool IsVarKeyDuplicateLocally(string varKey, string? teamId, string? excludeItemId)
            => IsVarKeyDuplicateLocally(varKey, teamId, excludeItemId == null ? null : new HashSet<string>(StringComparer.Ordinal) { excludeItemId });

        /// <summary>
        /// 变量名本地唯一性校验（多排除 ID 版：整组编辑时排除组内全部成员）。
        /// </summary>
        private bool IsVarKeyDuplicateLocally(string varKey, string? teamId, ISet<string>? excludeIds)
        {
            bool SameScope(DataDashboardItem di)
            {
                if (excludeIds != null && excludeIds.Contains(di.Id)) return false;
                if (string.IsNullOrEmpty(di.VarKey)) return false;
                if (!string.Equals(di.VarKey, varKey, StringComparison.OrdinalIgnoreCase)) return false;
                bool diPersonal = string.IsNullOrEmpty(di.TeamId);
                bool targetPersonal = string.IsNullOrEmpty(teamId);
                return (diPersonal && targetPersonal) || (!diPersonal && !targetPersonal && di.TeamId == teamId);
            }
            bool PanelHas(PanelItem panel)
            {
                if (panel.DashboardItems != null && panel.DashboardItems.Any(SameScope)) return true;
                if (panel.ChildPanels != null)
                    foreach (var child in panel.ChildPanels)
                        if (PanelHas(child)) return true;
                return false;
            }

            var app = (App)Application.Current;
            foreach (var win in app.WindowConfigs.Windows)
                foreach (var panel in win.Panels)
                    if (PanelHas(panel)) return true;
            return app.WindowConfigs.BackgroundDashboardItems.Any(SameScope);
        }

        /// <summary>
        /// 收集同作用域（同为个人，或同一团队）内已被占用的变量名：跨所有窗口面板与后台数据项（排除 excludeIds），
        /// 另含本地变量集（后端唯一性校验包含变量集表）。供自动命名避让与子变量（varN 占位名）撞名静默改名。
        /// </summary>
        private void CollectVarKeysLocally(string? teamId, ISet<string>? excludeIds, HashSet<string> result)
        {
            void Scan(DataDashboardItem di)
            {
                if (excludeIds != null && excludeIds.Contains(di.Id)) return;
                if (string.IsNullOrEmpty(di.VarKey)) return;
                bool diPersonal = string.IsNullOrEmpty(di.TeamId);
                bool targetPersonal = string.IsNullOrEmpty(teamId);
                if ((diPersonal && targetPersonal) || (!diPersonal && !targetPersonal && di.TeamId == teamId))
                    result.Add(di.VarKey!);
            }
            void ScanPanel(PanelItem panel)
            {
                if (panel.DashboardItems != null)
                    foreach (var di in panel.DashboardItems) Scan(di);
                if (panel.ChildPanels != null)
                    foreach (var child in panel.ChildPanels) ScanPanel(child);
            }

            var app = (App)Application.Current;
            foreach (var win in app.WindowConfigs.Windows)
                foreach (var panel in win.Panels)
                    ScanPanel(panel);
            foreach (var di in app.WindowConfigs.BackgroundDashboardItems) Scan(di);
            foreach (var vs in Services.VariableSetService.Instance.GetItems())
                if (!string.IsNullOrEmpty(vs.VarKey)) result.Add(vs.VarKey!);
        }

        #endregion

        #region 窗口级工具栏

        /// <summary>
        /// "工具"菜单展开时动态填充可切换的工具选项
        /// </summary>
        private void ToolsMenu_SubmenuOpened(object sender, RoutedEventArgs e)
        {
            var menu = sender as MenuItem;
            if (menu == null) return;
            PopulateToolsMenu(menu);
        }

        /// <summary>
        /// 填充"工具"菜单项（底部右键菜单与窗口右上角菜单共用，保证两处内容一致）。
        /// 均为直接执行类工具；可勾选的显示开关在“显示设置”中。
        /// </summary>
        public void PopulateToolsMenu(MenuItem menu)
        {
            menu.Items.Clear();

            if (_currentWindowConfig == null)
            {
                menu.Items.Add(new MenuItem { Header = Framework.Lang.T("nativePanel.windowConfigurationNotLoaded"), IsEnabled = false });
                return;
            }

            var availableTools = new (string Header, Action Action)[]
            {
                (Framework.Lang.T("nativePanel.windowTeleport"), (Action)ShowWindowTeleportTool),
                (Framework.Lang.T("nativePanel.windowTitleLocker"), (Action)ShowTitleLockTool),
                (Framework.Lang.T("market.pluginEditor"), (Action)ShowPluginEditorTool),
                (Framework.Lang.T("nativePanel.usageStatistics"), () => UsageStatsButton_Click(this, new RoutedEventArgs())),
                // 后续可以在这里添加更多工具
            };

            foreach (var (header, action) in availableTools)
            {
                Action act = action;
                // Header 用纯字符串：Styles.xaml 的全局 MenuItem 隐式样式会通过 HeaderTemplate
                // 自动将字符串渲染为彩色 emoji。不能手动设为 Emoji.Wpf.TextBlock（UIElement），
                // 否则会与 HeaderTemplate 冲突，绑定到该对象并调 ToString 显示类型名
                var mi = new MenuItem { Header = header };
                mi.Click += (s, ev) => act();
                menu.Items.Add(mi);
            }
        }

        /// <summary>
        /// 填充"添加卡片"菜单项（窗口右上角菜单使用，与空白处右键的 addModuleMenu 保持一致；
        /// 复用同一组 Click 处理函数，新卡片添加到当前窗口顶层）。
        /// </summary>
        public void PopulateAddModuleMenu(MenuItem menu)
        {
            menu.Items.Clear();

            MenuItem Make(string header, RoutedEventHandler click)
            {
                var mi = new MenuItem { Header = header };
                mi.Click += click;
                return mi;
            }

            menu.Items.Add(Make(Framework.Lang.T("common.group"), AddGroupPanel_Click));
            menu.Items.Add(new Separator());
            menu.Items.Add(Make(Framework.Lang.T("common.shortcut"), AddQuickGroupPanel_Click));
            menu.Items.Add(Make(Framework.Lang.T("common.stickyNotes"), AddStickyNotesPanel_Click));
            menu.Items.Add(Make(Framework.Lang.T("common.todayTodos"), AddTodoPanel_Click));
            menu.Items.Add(Make(Framework.Lang.T("common.clipboardFavorites"), AddClipboardPanel_Click));
            menu.Items.Add(Make(Framework.Lang.T("common.systemInfo"), AddSystemMonitorPanel_Click));
            // 暂时隐藏「使用统计」入口（需要时取消注释恢复）
            // menu.Items.Add(Make(Framework.Lang.T("common.usageStatistics"), AddUsageStatsPanel_Click));
            menu.Items.Add(Make(Framework.Lang.T("common.screenTime"), AddScreenTimePanel_Click));
            menu.Items.Add(Make(Framework.Lang.T("common.fileArea"), AddFileAreaPanel_Click));
            menu.Items.Add(Make(Framework.Lang.T("common.dataDashboard"), AddDataDashboard_Click));

            menu.Items.Add(Make(Framework.Lang.T("common.timer"), AddTimerPanel_Click));
            menu.Items.Add(Make(Framework.Lang.T("common.countdown"), AddCountdownPanel_Click));
            menu.Items.Add(Make(Framework.Lang.T("common.pomodoroAlarm"), AddPomodoroPanel_Click));
            menu.Items.Add(Make(Framework.Lang.T("common.signalLight"), AddSignalLightPanel_Click));
            menu.Items.Add(Make(Framework.Lang.T("common.checkIn"), AddCheckInPanel_Click));
            menu.Items.Add(Make(Framework.Lang.T("common.imageCarousel"), AddImageCarouselPanel_Click));
            menu.Items.Add(Make(Framework.Lang.T("common.dailyActivity"), AddDailyActivityPanel_Click));
            menu.Items.Add(Make(Framework.Lang.T("common.calendar"), AddCalendarPanel_Click));
            // 暂时隐藏「数字员工」入口（需要时取消注释恢复）
            // menu.Items.Add(Make(Framework.Lang.T("common.digitalEmployees"), AddDigitalEmployeePanel_Click));
            menu.Items.Add(Make(Framework.Lang.T("common.friends"), AddFriendPanel_Click));
            menu.Items.Add(Make(Framework.Lang.T("settings.baiduSearch"), AddWebBaiduPanel_Click));
            menu.Items.Add(new Separator());

            // 添加数据块：子菜单展开时动态加载（与右键菜单共用 AddDataBlockMenu_SubmenuOpened）
            var dataBlockSub = new MenuItem { Header = Framework.Lang.T("nativePanel.addDataBlock") };
            dataBlockSub.Items.Add(new MenuItem { Header = Framework.Lang.T("nativePanel.loading"), IsEnabled = false });
            dataBlockSub.SubmenuOpened += AddDataBlockMenu_SubmenuOpened;
            menu.Items.Add(dataBlockSub);

            // 插件子菜单：展开时动态加载已安装插件（与右键菜单共用 AddPluginMenu_SubmenuOpened）
            var pluginSub = new MenuItem { Header = Framework.Lang.T("common.plugins") };
            pluginSub.Items.Add(new MenuItem { Header = Framework.Lang.T("nativePanel.loading"), IsEnabled = false });
            pluginSub.SubmenuOpened += AddPluginMenu_SubmenuOpened;
            menu.Items.Add(pluginSub);

            menu.Items.Add(new Separator());
            menu.Items.Add(Make(Framework.Lang.T("nativePanel.addFromTeamComponent"), AddFromTeamLibrary_Click));
        }

        /// <summary>
        /// 切换工具显示状态
        /// </summary>
        private void ToggleTool(string key, bool isChecked, Action showAction)
        {
            if (_currentWindowConfig == null || _configManager == null) return;

            if (isChecked)
            {
                // 勾选：添加到启用列表
                if (!_currentWindowConfig.EnabledTools.Contains(key))
                {
                    _currentWindowConfig.EnabledTools.Add(key);
                }
                // 立即显示工具
                showAction();
            }
            else
            {
                // 取消勾选：从启用列表移除
                _currentWindowConfig.EnabledTools.Remove(key);
            }

            _configManager.Save();
            RefreshToolsBar();
        }

        /// <summary>
        /// 刷新底部工具栏显示
        /// </summary>
        private void RefreshToolsBar()
        {
            if (toolsBarContent == null || toolsBar == null) return;

            toolsBarContent.Children.Clear();

            if (_currentWindowConfig == null || _currentWindowConfig.EnabledTools.Count == 0)
            {
                toolsBar.Visibility = Visibility.Collapsed;
                return;
            }

            // 显示启用的工具按钮
            bool first = true;
            foreach (var toolKey in _currentWindowConfig.EnabledTools)
            {
                if (!first)
                {
                    // 添加分隔符
                    toolsBarContent.Children.Add(new Separator 
                    { 
                        Height = 1,
                        Margin = new Thickness(0, 3, 0, 3),
                    });
                }
                first = false;

                // 根据工具类型创建对应元素：语音输入为内联三行容器（按住录音/快捷键提示/手机扫码），
                // 其它为普通按钮；WindowTeleport/TitleLock 为直接使用的工具不在底部展示（返回 null）
                UIElement? toolElement = CreateToolElement(toolKey);
                if (toolElement != null)
                {
                    toolsBarContent.Children.Add(toolElement);
                }
            }

            toolsBar.Visibility = Visibility.Visible;
        }

        /// <summary>
        /// 显示窗口标题锁定器（选择窗口界面，与顶部菜单 / 设置-工具入口一致）
        /// </summary>
        private void ShowTitleLockTool()
        {
            var window = new TitleLockPickerWindow();
            // 获取主窗口作为Owner
            if (_mainWindow != null)
                window.Owner = _mainWindow;
            window.ShowDialog();
        }

        private void ShowPluginEditorTool()
        {
            var window = new SideDesk.Windows.PluginEditorWindow();
            window.Show();
        }

        /// <summary>
        /// 创建工具元素（按钮或容器）
        /// </summary>
        private UIElement? CreateToolElement(string toolKey)
        {
            // 语音输入工具返回StackPanel容器
            if (toolKey == "VoiceInput")
            {
                if (_voiceInputContainer == null)
                {
                    _voiceInputContainer = CreateVoiceInputContainer();
                }
                _voiceInputContainer.Visibility = Visibility.Visible;
                return _voiceInputContainer;
            }

            // 其他工具返回Button
            var btn = CreateToolButton(toolKey);
            return btn;
        }

        /// <summary>
        /// 创建工具按钮
        /// </summary>
        private Button? CreateToolButton(string toolKey)
        {
            Button? btn = toolKey switch
            {
                "ClipboardHistory" => new Button
                {
                    Content = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.clipboardHistory") },
                    Padding = new Thickness(8, 4, 8, 4),
                    MinHeight = 22,
                    Background = Brushes.Transparent,
                    Foreground = (Brush)FindResource("BrushTextMain"),
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    Tag = toolKey,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left
                },
                
                "AIChat" => new Button
                {
                    Content = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.aiAssistant") },
                    Padding = new Thickness(8, 4, 8, 4),
                    MinHeight = 22,
                    Background = Brushes.Transparent,
                    Foreground = (Brush)FindResource("BrushTextMain"),
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    Tag = toolKey,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left
                },
                
                "VoiceInput" => new Button
                {
                    Content = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("nativePanel.voiceInput") },
                    Padding = new Thickness(8, 4, 8, 4),
                    MinHeight = 22,
                    Background = Brushes.Transparent,
                    Foreground = (Brush)FindResource("BrushTextMain"),
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    Tag = toolKey,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left
                },
                
                // 窗口瞬移不需要在底部显示按钮，它是直接使用的工具
                // 窗口标题锁定器也不需要显示按钮，它是直接打开窗口的工具
                
                _ => null
            };

            if (btn != null)
            {
                btn.Click += (s, e) =>
                {
                    if (toolKey == "ClipboardHistory") ShowClipboardHistoryPopup(btn);
                    else if (toolKey == "AIChat") ShowAIChatTool();
                    else if (toolKey == "VoiceInput") ShowVoiceInputTool();
                };
            }

            return btn;
        }

        /// <summary>
        /// 显示剪贴板历史工具：弹出侧边 popup 列出最近 50 条（不再在底部内联展示）
        /// </summary>
        private void ShowClipboardHistoryTool()
        {
            ShowClipboardHistoryPopup(toolsBar);
        }

        /// <summary>
        /// 显示AI助手工具
        /// </summary>
        private void ShowAIChatTool()
        {
            AIChatButton_Click(this, new RoutedEventArgs());
        }

        /// <summary>
        /// 显示语音输入工具
        /// </summary>
        private void ShowVoiceInputTool()
        {
            try
            {
                // 创建容器（如果不存在）
                if (_voiceInputContainer == null)
                {
                    _voiceInputContainer = CreateVoiceInputContainer();
                }
                
                // 刷新工具栏，会自动包含语音输入
                RefreshToolsBar();
            }
            catch (Exception ex)
            {
                MessageBox.Show(Framework.Lang.TF("nativePanel.voiceInputInitializationFailed", ex.Message, ex.StackTrace), Framework.Lang.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private StackPanel? _voiceInputContainer;
        private Services.Voice.IVoiceRecognizer? _recognizer; // 引擎抽象（issue #44）：Whisper 优先、SAPI 兜底，由工厂选定
        private bool _isVoiceRecording = false;
        // 语音会话（热键或按钮长按触发）：累计识别文本；热键结束粘贴到焦点位置，按钮结束显示到浮动窗并复制剪贴板；
        // 按钮/状态控件引用供热键路径同步状态（工具栏未启用语音工具时容器仍会被创建）
        private bool _voiceSession = false;
        private bool _voiceSessionByHotkey = false;
        private string _voiceSessionText = "";
        // 暂时隐藏手机扫码入口，需要时改回 true
        private const bool ShowPhoneScanEntry = false;

        private TextBlock? _voiceStatusRef;
        private VoiceOrbButton? _voiceOrbRef;   // 圆形语音按钮（#84，状态视觉与气泡的唯一入口）
        private Border? _voiceScanRowRef;       // “手机扫码”行（悬停打开二维码浮层）
        private bool _voiceSessionByRemote = false; // 手机扫码远程会话标志（与热键/按钮路径互斥，避免误停）
        private Popup? _voiceQrPopup;
        private Image? _voiceQrImageRef;
        private TextBlock? _voiceQrStatusRef;

        /// <summary>语音识别文本变化（本轮会话累计值；空串表示会话开始，热键与按钮长按模式均触发）</summary>
        public event Action<string>? VoiceTextChanged;

        /// <summary>按钮长按语音会话结束（松开按钮），参数为本轮累计文本</summary>
        public event Action<string>? VoiceButtonSessionCompleted;
        
        // 瞬移窗口管理
        private List<TaskbarOverlayManager.WindowInfo> _teleportedWindows = new();
        private Border? _teleportWidget;
        private ListBox? _teleportListBox;

        private StackPanel CreateVoiceInputContainer()
        {
            var container = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Margin = new Thickness(0, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            // ① 圆形语音按钮（#84）：微屏 Logo 背景 + 中央"点我说话"，点击切换录音（不再按住）
            //    录音态隐藏 Logo 与文字，显示随音量震动的声波柱；状态从右侧气泡弹出
            var orb = new VoiceOrbButton();
            orb.Tooltip = Framework.Lang.TF("nativePanel.voiceHotkeyLine", VoiceStartHotkeyDisplay);
            var orbRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 2)
            };
            orbRow.Children.Add(orb.Element);

            // ② 快捷键提示（显示设置里的预置启动热键；修改见 设置-快捷键）
            var hotkeyText = new TextBlock
            {
                Text = Framework.Lang.TF("nativePanel.voiceHotkeyLine", VoiceStartHotkeyDisplay),
                FontSize = FS(10),
                Opacity = 0.75,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(6, 0, 6, 0)
            };
            // 前景显式挂动态资源（#83 用户反馈：该行没跟随 UI 配色）——
            // 原先它落在 BrushAccent 蓝底按钮上靠继承取白字，按钮改圆钮后宿主换成了面板底色，
            // 继承链落到默认前景（深色主题下黑字压深底）。动态引用同时兼顾主题实时切换。
            hotkeyText.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMain");

            // ③ 手机扫码（悬停浮动显示二维码，经后端 WS 中继远程语音）——由 ShowPhoneScanEntry 控制显隐，隐藏时不构建该行及悬停订阅（二维码浮层为懒构建，不会触发）
            Border? scanRow = null;
#pragma warning disable CS0162 // 有意保留的手机扫码入口代码：开关 ShowPhoneScanEntry 恒为 false（需要时改回 true），此分支当前不可达
            if (ShowPhoneScanEntry)
            {
                scanRow = new Border
                {
                    Background = Brushes.Transparent,
                    Padding = new Thickness(12, 2, 12, 4),
                    Cursor = Cursors.Hand
                };
                var scanText = new TextBlock
                {
                    Text = Framework.Lang.T("nativePanel.voiceScanWithPhone"),
                    FontSize = FS(10),
                    Opacity = 0.85,
                    TextAlignment = TextAlignment.Center
                };
                scanText.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMain"); // 同热键行：面板底色上要走主题正文色
                scanRow.Child = scanText;
            }
#pragma warning restore CS0162

            // 状态文本（圆钮下方的常驻状态行）
            var statusText = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("common.ready"),
                FontSize = FS(10),
                Opacity = 0.85,
                TextAlignment = TextAlignment.Center,
                Name = "VoiceInputStatus"
            };
            // 同样挂动态资源：状态行现在落在面板底色上，BrushAccentText（白）在浅色主题下会看不见
            statusText.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMain");
            // 空闲不留"就绪"行（#83 用户反馈）：文本回到就绪占位即收起，其余状态（聆听/识别/错误/远程）显示。
            // 所有状态写入统一走 SetVoiceStatus（Emoji.Wpf.TextBlock 没有 TextChanged 事件可挂）
            statusText.Visibility = Visibility.Collapsed;

            // 模型选择器（#71）：圆钮上方一行"当前模型"，点击上拉三段式选择器
            // （微屏提供的 API / 分割线 / 已添加自定义模型 / 底部添加）
            var modelRow = VoiceModelPicker.CreateRow();
            container.Children.Add(modelRow);
            container.Children.Add(orbRow);
            container.Children.Add(hotkeyText);
            container.Children.Add(statusText);
            if (scanRow != null) container.Children.Add(scanRow);

            // 保存控件引用：供全局热键/远程路径同步按钮状态（工具栏未启用语音工具时容器仍会被创建）
            _voiceOrbRef = orb;
            _voiceStatusRef = statusText;
            _voiceScanRowRef = scanRow;

            // 手机扫码行：悬停打开二维码浮层（鼠标移出后延迟关闭）——仅在入口可见时订阅，隐藏时浮层不会创建与打开
            if (scanRow != null)
            {
                var sr = scanRow;
                scanRow.MouseEnter += (s, e) => OpenVoiceQrPopup(sr);
                scanRow.MouseLeave += (s, e) => CloseVoiceQrPopupIfOutside();
            }

            // 初始化语音识别（切换录音的点击热区只在圆钮上，扫码行悬停不会误触发录音）
            InitializeSpeechRecognition(statusText, orb);

            return container;
        }

        /// <summary>设置里的语音启动热键展示值（空时回落默认 Ctrl+B）</summary>
        private static string VoiceStartHotkeyDisplay
        {
            get
            {
                var hk = (Application.Current as App)?.AppSettings?.VoiceStartHotkey;
                return string.IsNullOrWhiteSpace(hk) ? "Ctrl+B" : hk;
            }
        }

        private void InitializeSpeechRecognition(TextBlock statusText, VoiceOrbButton orb)
        {
            try
            {
                // 引擎由工厂选定（auto=SenseVoice 随包优先 → Whisper → SAPI 兜底，issue #44/#83）；SAPI 特有物
                //（语法/输入设备/麦克风恢复/RecognizeCompleted）已下沉到 SapiVoiceRecognizer
                _recognizer = Services.Voice.VoiceEngineFactory.Create();

                // 增量识别事件：会话模式（热键/按钮/远程）逐句累计并实时推送显示；否则保留单句行为
                _recognizer.SentenceRecognized += recognizedText =>
                {
                    Dispatcher.Invoke(() =>
                    {
                        if (_voiceSession)
                        {
                            _voiceSessionText += recognizedText;
                            var shown = Framework.Lang.TF("nativePanel.recognized", _voiceSessionText);
                            // 会话期间状态只走气泡一处（#83 用户反馈：底部状态行与气泡重复显示同一件事）
                            orb.ShowBubble(shown);
                            VoiceTextChanged?.Invoke(_voiceSessionText);
                        }
                        else
                        {
                            SetVoiceStatus(statusText, Framework.Lang.TF("nativePanel.recognized", recognizedText));
                            HandleVoiceInput(recognizedText);
                        }
                    });
                };

                // 收尾完成：退出录音态（圆钮复位为 Logo + "点我说话"，气泡延时收拢）
                _recognizer.Completed += () =>
                {
                    Dispatcher.Invoke(() =>
                    {
                        orb.SetRecording(false);
                        SetVoiceStatus(statusText, Framework.Lang.T("common.ready"));
                        _isVoiceRecording = false;
                        _voiceSession = false;
                        _voiceSessionByRemote = false; // 一并复位远程会话标志，避免残留影响下一轮会话的路径判定
                    });
                };

                // 声波动画供源：引擎逐帧能量（音频线程回调，OnLevel 只写一个 int 位模式，不切线程）
                _recognizer.InputLevel += orb.OnLevel;

                if (!_recognizer.IsAvailable)
                    SetVoiceStatus(statusText, Framework.Lang.TF("nativePanel.voiceInitializationFailed", "no available engine"));

                // 点击切换录音：点击开始，再点一次停止（不再按住；Ctrl+B 走同一套启停路径）
                orb.ToggleRequested += async on =>
                {
                    if (on)
                    {
                        StartVoiceFromButton();
                        return;
                    }
                    string text = await StopVoiceFromButtonAsync(); // 等待尾段冲刷完成（最后一句不丢）
                    if (!string.IsNullOrWhiteSpace(text))
                        VoiceButtonSessionCompleted?.Invoke(text);
                };
            }
            catch (Exception ex)
            {
                SetVoiceStatus(statusText, Framework.Lang.TF("nativePanel.voiceInitializationFailed", ex.Message));
            }
        }

        /// <summary>
        /// 语音状态行写入的唯一入口：文本为"就绪"占位时整行收起（#83 用户反馈：不需要就绪行），
        /// 其余状态（聆听/识别结果/初始化失败/远程）显示。所有状态写入路径都必须走这里，
        /// 否则会出现"该显示时没显示/该收起时留一行空文案"的不一致。
        /// </summary>
        private static void SetVoiceStatus(TextBlock status, string text)
        {
            status.Text = text;
            status.Visibility = text == Framework.Lang.T("common.ready") ? Visibility.Collapsed : Visibility.Visible;
        }

        private void StartVoiceRecognition(TextBlock statusText, VoiceOrbButton? orb)
        {
            try
            {
                _isVoiceRecording = true;
                // Logo/文字隐藏 → 声波柱随音量震动（热键与远程路径同样走这里）；
                // "正在聆听"只出现在圆钮气泡这一处（#83 用户反馈：底部状态行重复，已去掉）
                orb?.SetRecording(true);
                // 开麦延后到本帧绘制之后再执行（#83 用户反馈"点了按钮字慢半拍才出来"）：
                // 下面这些都会阻塞 UI 线程——WaveInEvent.StartRecording 要打开音频设备，
                // 浮动窗刷新要建窗/布局；同步执行会把"正在聆听"的可见时刻推到它们之后。
                // 视觉属性先改，帧末即绘；慢活排在渲染之后，两处状态因此同时上屏。
                DeferAfterPaint(() =>
                {
                    try
                    {
                        // 极快双击（点开→点停排在同一帧）会让停止先于开麦执行：此时不要再开麦，
                        // 否则麦克风会在"已停止"状态下打开且无人收尾
                        if (!_isVoiceRecording) return;
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        _recognizer?.StartMic();
                        // 开麦耗时留痕（#83）：用户可见的"状态上屏延迟"就来自这里与浮动窗刷新
                        Framework.RuntimeLog.Debug("Voice", $"开麦耗时 {sw.ElapsedMilliseconds}ms（延后到绘制之后执行）");
                    }
                    catch (Exception ex)
                    {
                        SetVoiceStatus(statusText, Framework.Lang.TF("nativePanel.failedToStart", ex.Message));
                        _isVoiceRecording = false;
                        orb?.SetRecording(false);
                    }
                });
            }
            catch (Exception ex)
            {
                SetVoiceStatus(statusText, Framework.Lang.TF("nativePanel.failedToStart", ex.Message));
                _isVoiceRecording = false;
                orb?.SetRecording(false);
            }
        }

        /// <summary>
        /// 把动作排到本帧绘制之后执行（Background 优先级低于 Render）：用于"先把状态显示出来，
        /// 再做会阻塞 UI 线程的慢活"的场景。异常不得逃逸——后台优先级回调里抛出会打崩进程。
        /// </summary>
        private void DeferAfterPaint(Action action) =>
            Dispatcher.BeginInvoke(DispatcherPriority.Background, action);

        /// <summary>停止并等待引擎收尾（SenseVoice/Whisper 冲刷尾段需等待转写；SAPI 即时返回，UI 复位由 Completed 驱动）</summary>
        private async Task StopVoiceRecognitionAsync(TextBlock statusText)
        {
            try
            {
                if (_recognizer != null) await _recognizer.StopAsync();
                _isVoiceRecording = false;
            }
            catch (Exception ex)
            {
                SetVoiceStatus(statusText, Framework.Lang.TF("nativePanel.failedToStop", ex.Message));
            }
        }

        /// <summary>当前是否正在语音识别（含热键/按钮会话；供多主窗口去重）</summary>
        public bool IsVoiceRecording => _isVoiceRecording;

        /// <summary>
        /// 全局热键启动语音识别：开始累计会话，底部语音按钮同步变为“正在聆听”红色状态。
        /// 返回 false 表示启动失败（引擎不可用等）。
        /// </summary>
        public bool StartVoiceFromHotkey()
        {
            try
            {
                if (_isVoiceRecording) return true;
                if (_voiceInputContainer == null) _voiceInputContainer = CreateVoiceInputContainer();
                if (_voiceOrbRef == null || _voiceStatusRef == null
                    || _recognizer == null || !_recognizer.IsAvailable) return false;

                _voiceSession = true;
                _voiceSessionByHotkey = true;
                _voiceSessionText = "";
                StartVoiceRecognition(_voiceStatusRef, _voiceOrbRef);
                // 浮动窗占位延后（建窗/布局是 UI 线程慢活，排前面会拖住圆钮上屏，见 DeferAfterPaint）
                DeferAfterPaint(() => VoiceTextChanged?.Invoke(""));
                return _isVoiceRecording;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[VoiceHotkey] start failed: {ex.Message}");
                _voiceSession = false;
                return false;
            }
        }

        /// <summary>
        /// 全局热键停止语音识别：返回本轮会话累计文本（仅热键启动的会话；按钮状态由 RecognizeCompleted 复位）。
        /// </summary>
        public async Task<string> StopVoiceFromHotkeyAsync()
        {
            if (!_voiceSession || !_voiceSessionByHotkey) return "";
            if (_voiceStatusRef != null)
                await StopVoiceRecognitionAsync(_voiceStatusRef);
            _voiceSession = false;
            string text = _voiceSessionText;
            _voiceSessionText = "";
            return text;
        }

        /// <summary>圆钮点击说话：第一次点击开始录音（累计会话）</summary>
        private void StartVoiceFromButton()
        {
            try
            {
                if (_isVoiceRecording) return;
                if (_voiceOrbRef == null || _voiceStatusRef == null
                    || _recognizer == null || !_recognizer.IsAvailable) return;

                _voiceSession = true;
                _voiceSessionByHotkey = false;
                _voiceSessionText = "";
                StartVoiceRecognition(_voiceStatusRef, _voiceOrbRef);
                // 浮动窗占位延后（同上：先让圆钮/气泡上屏）
                DeferAfterPaint(() => VoiceTextChanged?.Invoke(""));
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[VoiceButton] start failed: {ex.Message}");
                _voiceSession = false;
            }
        }

        /// <summary>圆钮再点一次停止录音，返回本轮累计文本（远程会话进行中时忽略，避免误停远程识别）</summary>
        private async Task<string> StopVoiceFromButtonAsync()
        {
            if (!_voiceSession || _voiceSessionByHotkey || _voiceSessionByRemote) return "";
            if (_voiceStatusRef != null)
                await StopVoiceRecognitionAsync(_voiceStatusRef);
            _voiceSession = false;
            string text = _voiceSessionText;
            _voiceSessionText = "";
            return text;
        }

        // ==================== 手机扫码远程语音会话 ====================

        /// <summary>
        /// 手机扫码远程会话启动：把手机经后端 WS 中继的音频流喂给识别引擎（流式转写）。
        /// 与本地会话互斥：本地正在录音或会话进行中时返回 false；引擎不可用等启动失败也返回 false。
        /// </summary>
        public bool StartVoiceFromRemote(System.IO.Stream audioStream)
        {
            try
            {
                if (_isVoiceRecording || _voiceSession) return false;
                if (_voiceInputContainer == null) _voiceInputContainer = CreateVoiceInputContainer();
                if (_voiceOrbRef == null || _voiceStatusRef == null
                    || _recognizer == null || !_recognizer.IsAvailable) return false;

                _voiceSession = true;
                _voiceSessionByHotkey = false;
                _voiceSessionByRemote = true;
                _voiceSessionText = "";
                // 音频格式为冻结协议：16kHz/16bit/单声道裸 PCM（经阻塞缓冲流喂入）；
                // 麦克风恢复（SAPI 特有）已下沉到 SapiVoiceRecognizer 收尾自动处理
                _recognizer.StartStream(audioStream);
                StartVoiceRecognition(_voiceStatusRef, _voiceOrbRef);
                if (_voiceStatusRef != null) SetVoiceStatus(_voiceStatusRef, Framework.Lang.T("nativePanel.voiceRemoteListening"));
                DeferAfterPaint(() => VoiceTextChanged?.Invoke("")); // 浮动窗占位延后（同上）
                return _isVoiceRecording;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[MobileVoice] remote start failed: {ex.Message}");
                _voiceSession = false;
                _voiceSessionByRemote = false;
                return false;
            }
        }

        /// <summary>
        /// 手机扫码远程会话停止：返回本轮累计文本（识别收尾由引擎完成，按钮状态由 RecognizeCompleted 复位）。
        /// 结束后在 RecognizeCompleted 中恢复麦克风输入，确保本地按住录音之后仍可用；
        /// 异常中止（手机断连/超时）同样走此路径，是否粘贴由编排层定夺。
        /// </summary>
        public async Task<string> StopVoiceFromRemoteAsync()
        {
            if (!_voiceSession || !_voiceSessionByRemote) return "";
            _voiceSessionByRemote = false;
            if (_voiceStatusRef != null)
                await StopVoiceRecognitionAsync(_voiceStatusRef);
            _voiceSession = false;
            string text = _voiceSessionText;
            _voiceSessionText = "";
            return text;
        }

        // ==================== 手机扫码二维码浮层 ====================

        /// <summary>构建手机扫码二维码浮层（懒构建；二维码图 + 扫码提示 + 状态文本）</summary>
        private void EnsureVoiceQrPopup(Border scanRow)
        {
            if (_voiceQrPopup != null) return;

            var qrImage = new Image { Width = 160, Height = 160, Margin = new Thickness(0, 0, 0, 8) };
            var hint = new TextBlock
            {
                Text = Framework.Lang.T("nativePanel.voiceQrHint"),
                FontSize = 11,
                TextAlignment = TextAlignment.Center,
                Foreground = (Brush)FindResource("BrushTextMuted"),
                Margin = new Thickness(0, 0, 0, 4)
            };
            var status = new TextBlock
            {
                Text = Framework.Lang.T("nativePanel.voiceWaitingPhone"),
                FontSize = 11,
                TextAlignment = TextAlignment.Center,
                Foreground = (Brush)FindResource("BrushTextSec")
            };
            var box = new StackPanel { Orientation = Orientation.Vertical };
            box.Children.Add(qrImage);
            box.Children.Add(hint);
            box.Children.Add(status);

            var popupBorder = new Border
            {
                Background = (Brush)FindResource("BrushBG"),
                BorderBrush = (Brush)FindResource("BrushBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = Services.ThemeTokens.Radius(8),
                Padding = new Thickness(12),
                Child = box
            };
            popupBorder.MouseLeave += (s, e) => CloseVoiceQrPopupIfOutside();

            _voiceQrPopup = new Popup
            {
                Child = popupBorder,
                PlacementTarget = _voiceOrbRef?.Element ?? scanRow,
                Placement = PlacementMode.Top,
                // StaysOpen=true：手动按悬停区域关闭（StaysOpen=false 会捕获鼠标，干扰工具栏悬停态）
                StaysOpen = true,
                AllowsTransparency = true
            };
            _voiceQrImageRef = qrImage;
            _voiceQrStatusRef = status;

            // 远程会话状态同步到浮层（事件在 WS 线程触发，处理器内切 UI 线程）；
            // 提为命名处理器并在面板 Unloaded 退订，避免单例服务订阅闭包造成面板泄漏
            MobileVoiceService.Instance.SessionStarted += VoiceQrPopup_OnSessionStarted;
            MobileVoiceService.Instance.SessionStopRequested += VoiceQrPopup_OnSessionStop;
            MobileVoiceService.Instance.SessionAborted += VoiceQrPopup_OnSessionAborted;
        }

        /// <summary>浮层状态同步：手机已连接（命名处理器，Unloaded 时退订）</summary>
        private void VoiceQrPopup_OnSessionStarted(string code)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_voiceQrStatusRef != null) _voiceQrStatusRef.Text = Framework.Lang.T("nativePanel.voicePhoneConnected");
                if (_voiceStatusRef != null && !_isVoiceRecording) SetVoiceStatus(_voiceStatusRef, Framework.Lang.T("nativePanel.voicePhoneConnected"));
            }));
        }

        /// <summary>浮层状态同步：手机松手会话结束 → 复位为等待连接（命名处理器，Unloaded 时退订）</summary>
        private void VoiceQrPopup_OnSessionStop()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_voiceQrStatusRef != null) _voiceQrStatusRef.Text = Framework.Lang.T("nativePanel.voiceWaitingPhone");
            }));
        }

        /// <summary>浮层状态同步：会话异常中止（手机断连/超时/后端断连）→ 复位为等待连接（命名处理器，Unloaded 时退订）</summary>
        private void VoiceQrPopup_OnSessionAborted()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_voiceQrStatusRef != null) _voiceQrStatusRef.Text = Framework.Lang.T("nativePanel.voiceWaitingPhone");
            }));
        }

        /// <summary>悬停“手机扫码”行：打开二维码浮层并获取配对码（活动会话期间复用当前码，不轮换）</summary>
        private async void OpenVoiceQrPopup(Border scanRow)
        {
            try
            {
                EnsureVoiceQrPopup(scanRow);
                if (_voiceQrPopup == null || _voiceQrStatusRef == null || _voiceQrImageRef == null) return;
                _voiceQrPopup.IsOpen = true;

                // 后端 WS 未连接时无法声明配对码：不渲染二维码，仅提示（浮层保持打开展示文案）
                if (!BackendWebSocketService.Instance.IsConnected)
                {
                    _voiceQrImageRef.Source = null;
                    _voiceQrStatusRef.Text = Framework.Lang.T("nativePanel.voiceBackendNotConnected");
                    return;
                }

                _voiceQrStatusRef.Text = Framework.Lang.T("nativePanel.voiceWaitingPhone");

                var code = await MobileVoiceService.Instance.ClaimNewCodeAsync();
                if (_voiceQrPopup?.IsOpen != true) return; // 悬停已结束，丢弃本次二维码
                var url = Constants.URLs.FrontendBaseUrl + "/#/voice?code=" + code;
                _voiceQrImageRef.Source = QrPngToBitmapImage(GenerateQrPng(url));
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[MobileVoice] open QR popup failed: {ex.Message}");
                if (_voiceQrStatusRef != null)
                    _voiceQrStatusRef.Text = Framework.Lang.TF("nativePanel.voiceInitializationFailed", ex.Message);
            }
        }

        /// <summary>鼠标离开行/浮层时延迟判定关闭：仅当两者都不再悬停时才关（避免行→浮层过渡途中闪关）</summary>
        private void CloseVoiceQrPopupIfOutside()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_voiceQrPopup == null || !_voiceQrPopup.IsOpen) return;
                bool overPopup = _voiceQrPopup.Child is FrameworkElement pc && pc.IsMouseOver;
                bool overScanRow = _voiceScanRowRef is Border sr && sr.IsMouseOver;
                if (!overPopup && !overScanRow) _voiceQrPopup.IsOpen = false;
            }), DispatcherPriority.Background);
        }

        /// <summary>生成二维码 PNG 字节（QRCoder 纯托管，不依赖 System.Drawing；冻结协议：内容 = 前端基址 + /#/voice?code=配对码）</summary>
        private static byte[] GenerateQrPng(string content)
        {
            using var generator = new QRCoder.QRCodeGenerator();
            var qrData = generator.CreateQrCode(content, QRCoder.QRCodeGenerator.ECCLevel.M);
            using var pngQr = new QRCoder.PngByteQRCode(qrData);
            return pngQr.GetGraphic(8); // 8px/模块，缩放展示约 160px
        }

        private static BitmapImage QrPngToBitmapImage(byte[] png)
        {
            var bi = new BitmapImage();
            using (var ms = new System.IO.MemoryStream(png))
            {
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.StreamSource = ms;
                bi.EndInit();
            }
            bi.Freeze();
            return bi;
        }

        private void HandleVoiceInput(string recognizedText)
        {
            // 这里可以扩展：将语音识别结果发送到AI对话、剪贴板等
            // 示例：显示消息框
            // MessageBox.Show($"识别结果：{recognizedText}", "语音输入", MessageBoxButton.OK, MessageBoxImage.Information);
            
            // 或者可以将文本复制到剪贴板
            try
            {
                Clipboard.SetText(recognizedText);
            }
            catch { }
        }

        /// <summary>
        /// 显示窗口瞬移工具
        /// </summary>
        private void ShowWindowTeleportTool()
        {
            try
            {
                // 获取任务栏窗口列表
                var windows = TaskbarOverlayManager.GetTaskbarWindows();
                if (windows.Count == 0)
                {
                    MessageBox.Show(Framework.Lang.T("nativePanel.noAvailableTaskbarWindows"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                // 创建窗口选择对话框
                var pickerDialog = new Window
                {
                    Title = Framework.Lang.T("nativePanel.windowTeleportSelectThe"),
                    Width = 600,
                    Height = 500,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Owner = _mainWindow,
                    ResizeMode = ResizeMode.CanResize,
                    Background = (Brush)FindResource("BrushDialogBG")
                };

                var mainPanel = new DockPanel { Margin = new Thickness(20) };
                
                // 顶部说明
                var headerText = new Emoji.Wpf.TextBlock
                {
                    Text = Framework.Lang.T("nativePanel.teleportHint"),
                    FontSize = 12,
                    Foreground = (Brush)FindResource("BrushTextMuted"),
                    Margin = new Thickness(0, 0, 0, 15),
                    TextWrapping = TextWrapping.Wrap
                };
                DockPanel.SetDock(headerText, Dock.Top);
                mainPanel.Children.Add(headerText);

                // 窗口列表
                var windowListBox = new ListBox
                {
                    Margin = new Thickness(0, 0, 0, 15),
                    Background = (Brush)FindResource("BrushInputBG"),
                    BorderThickness = new Thickness(1),
                    BorderBrush = (Brush)FindResource("BrushBorder")
                };

                // 填充窗口列表
                foreach (var win in windows)
                {
                    var itemPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8) };

                    // 图标
                    if (win.Icon != null)
                    {
                        itemPanel.Children.Add(new Image
                        {
                            Source = win.Icon,
                            Width = 24,
                            Height = 24,
                            Margin = new Thickness(0, 0, 12, 0)
                        });
                    }

                    // 窗口信息
                    var infoPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    infoPanel.Children.Add(new Emoji.Wpf.TextBlock
                    {
                        Text = win.Title,
                        FontWeight = FontWeights.Bold,
                        Foreground = (Brush)FindResource("BrushTextMain"),
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    infoPanel.Children.Add(new Emoji.Wpf.TextBlock
                    {
                        Text = Framework.Lang.TF("window.processLabel", win.ProcessName),
                        FontSize = 11,
                        Margin = new Thickness(0, 3, 0, 0),
                        Foreground = (Brush)FindResource("BrushTextMuted")
                    });

                    itemPanel.Children.Add(infoPanel);

                    var listBoxItem = new ListBoxItem { Content = itemPanel, Tag = win };
                    windowListBox.Items.Add(listBoxItem);
                }

                DockPanel.SetDock(windowListBox, Dock.Top);
                mainPanel.Children.Add(windowListBox);

                // 底部按钮
                var buttonPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                DockPanel.SetDock(buttonPanel, Dock.Bottom);

                var teleportBtn = new Button
                {
                    Content = Framework.Lang.T("nativePanel.teleportToLeft"),
                    Width = 140,
                    Height = 35,
                    Margin = new Thickness(0, 0, 10, 0),
                    Background = (Brush)FindResource("BrushAccent"),
                    Foreground = (Brush)FindResource("BrushAccentText"),
                    FontWeight = FontWeights.Bold
                };

                var cancelBtn = new Button
                {
                    Content = Framework.Lang.T("common.cancel"),
                    Width = 80,
                    Height = 35
                };

                buttonPanel.Children.Add(teleportBtn);
                buttonPanel.Children.Add(cancelBtn);
                mainPanel.Children.Add(buttonPanel);

                pickerDialog.Content = mainPanel;

                // 瞬移按钮点击事件
                teleportBtn.Click += (s, e) =>
                {
                    if (windowListBox.SelectedItem is ListBoxItem selectedItem && selectedItem.Tag is TaskbarOverlayManager.WindowInfo selectedWindow)
                    {
                        TeleportWindowToDock(selectedWindow);
                        pickerDialog.DialogResult = true;
                        pickerDialog.Close();
                    }
                    else
                    {
                        MessageBox.Show(Framework.Lang.T("nativePanel.selectWindowFirst"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                };

                // 取消按钮点击事件
                cancelBtn.Click += (s, e) =>
                {
                    pickerDialog.DialogResult = false;
                    pickerDialog.Close();
                };

                // 双击瞬移
                windowListBox.MouseDoubleClick += (s, e) =>
                {
                    if (windowListBox.SelectedItem is ListBoxItem selectedItem && selectedItem.Tag is TaskbarOverlayManager.WindowInfo selectedWindow)
                    {
                        TeleportWindowToDock(selectedWindow);
                        pickerDialog.DialogResult = true;
                        pickerDialog.Close();
                    }
                };

                pickerDialog.ShowDialog();
            }
            catch (Exception ex)
            {
                MessageBox.Show(Framework.Lang.TF("nativePanel.openTeleportFailed", ex.Message), Framework.Lang.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// 将窗口瞬移到左侧Dock区域
        /// </summary>
        private void TeleportWindowToDock(TaskbarOverlayManager.WindowInfo windowInfo)
        {
            try
            {
                IntPtr hwnd = windowInfo.Handle;

                // 1. 如枟窗口最小化，先恢复
                if (NativeMethods.IsIconic(hwnd))
                {
                    NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
                }

                // ✅ 2. 先从任务栏隐藏窗口（在移动之前）
                HideWindowFromTaskbar(hwnd);

                // 3. 获取主屏幕工作区
                var workingArea = SystemParameters.WorkArea;

                // 4. 计算左侧区域位置（左侧 1/3 宽度）
                int dockWidth = (int)(workingArea.Width / 3);
                int dockHeight = (int)workingArea.Height;
                int dockX = (int)workingArea.Left;
                int dockY = (int)workingArea.Top;

                // 5. 移动窗口到左侧
                NativeMethods.SetWindowPos(hwnd, IntPtr.Zero,
                    dockX, dockY, dockWidth, dockHeight,
                    0); // 无特殊标志

                // 6. 添加到瞬移窗口列表
                if (!_teleportedWindows.Any(w => w.Handle == hwnd))
                {
                    _teleportedWindows.Add(windowInfo);
                }

                // ✅ 启动最大化守护（工具窗口最大化会铺满整个显示器，需收敛到工作区）
                EnsureTeleportMaximizeGuard();

                // 7. 更新UI显示
                UpdateTeleportWidget();

                Framework.RuntimeLog.Debug($"window teleported to left dock area: {windowInfo.Title}");
            }
            catch (Exception ex)
            {
                MessageBox.Show(Framework.Lang.TF("nativePanel.moveWindowFailed", ex.Message), Framework.Lang.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // 瞬移窗口最大化守护：瞬移后窗口变为工具窗口（WS_EX_TOOLWINDOW），
        // 工具窗口最大化会铺满整个显示器（盖住 AppBar 与任务栏），
        // 而窗口属于其他进程无法子类化拦截，故周期性检测并收敛到工作区
        private DispatcherTimer? _teleportMaximizeGuard;

        /// <summary>
        /// 根据瞬移列表启停最大化守护定时器
        /// </summary>
        private void EnsureTeleportMaximizeGuard()
        {
            if (_teleportMaximizeGuard == null)
            {
                _teleportMaximizeGuard = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
                _teleportMaximizeGuard.Tick += (s, e) => ClampTeleportedMaximizedWindows();
            }

            if (_teleportedWindows.Count > 0) _teleportMaximizeGuard.Start();
            else _teleportMaximizeGuard.Stop();
        }

        /// <summary>
        /// 把处于最大化状态的瞬移窗口收敛到所在显示器的工作区（已扣除 AppBar 与任务栏）。
        /// 顺带清理已关闭的窗口
        /// </summary>
        private void ClampTeleportedMaximizedWindows()
        {
            bool listChanged = false;

            for (int i = _teleportedWindows.Count - 1; i >= 0; i--)
            {
                IntPtr hwnd = _teleportedWindows[i].Handle;

                // 窗口已关闭：从瞬移列表移除
                if (!NativeMethods.IsWindow(hwnd))
                {
                    _teleportedWindows.RemoveAt(i);
                    listChanged = true;
                    continue;
                }

                if (!NativeMethods.IsZoomed(hwnd)) continue;

                var hMonitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
                var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (!NativeMethods.GetMonitorInfo(hMonitor, ref monitorInfo)) continue;

                NativeMethods.GetWindowRect(hwnd, out var rect);
                var work = monitorInfo.rcWork;

                // 正常最大化时窗口框架会向工作区外延伸几个像素（不可见边框），留容差；
                // 超出容差说明铺满了整个显示器，需要收敛
                const int tolerance = 16;
                if (rect.Left >= work.Left - tolerance && rect.Top >= work.Top - tolerance &&
                    rect.Right <= work.Right + tolerance && rect.Bottom <= work.Bottom + tolerance)
                    continue;

                NativeMethods.SetWindowPos(hwnd, IntPtr.Zero,
                    work.Left, work.Top, work.Right - work.Left, work.Bottom - work.Top,
                    SetWindowPosFlags.SWP_NOZORDER | SetWindowPosFlags.SWP_NOACTIVATE | SetWindowPosFlags.SWP_FRAMECHANGED);
                Framework.RuntimeLog.Debug($"teleported window maximize clamped to work area: {hwnd}");
            }

            if (listChanged) UpdateTeleportWidget();
            if (_teleportedWindows.Count == 0) _teleportMaximizeGuard?.Stop();
        }

        /// <summary>
        /// 从任务栏隐藏窗口
        /// </summary>
        private void HideWindowFromTaskbar(IntPtr hwnd)
        {
            try
            {
                // 加 WS_EX_TOOLWINDOW 并清除 WS_EX_APPWINDOW（后者存在时会强制进任务栏，优先于 TOOLWINDOW）
                // 与 DataPollingService 的 app 窗口去任务栏方案保持一致。
                // 曾实验过仅用 ITaskbarList.DeleteTab 不改样式的方案，实测 Win10/11 上无效，已弃用
                long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
                exStyle = (exStyle | NativeMethods.WS_EX_TOOLWINDOW) & ~NativeMethods.WS_EX_APPWINDOW;
                NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, exStyle);

                // 强制刷新窗口框架，确保任务栏立即移除该窗口的按钮
                NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                    SetWindowPosFlags.SWP_NOMOVE | SetWindowPosFlags.SWP_NOSIZE | SetWindowPosFlags.SWP_NOZORDER |
                    SetWindowPosFlags.SWP_NOACTIVATE | SetWindowPosFlags.SWP_FRAMECHANGED);

                Framework.RuntimeLog.Debug($"window hidden from taskbar: {hwnd}");
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"failed to hide taskbar icon: {ex.Message}");
            }
        }

        /// <summary>
        /// 更新瞬移窗口区UI
        /// </summary>
        private void UpdateTeleportWidget()
        {
            // 如果没有瞬移窗口，隐藏卡片
            if (_teleportedWindows.Count == 0)
            {
                if (_teleportWidget != null)
                {
                    _teleportWidget.Visibility = Visibility.Collapsed;
                }
                return;
            }

            // 创建或更新卡片
            if (_teleportWidget == null)
            {
                _teleportWidget = CreateTeleportWidget();
            }

            // RenderPanels 全量重绘会清空 dynamicContent，卡片会被甩出视觉树；
            // 只要不在树里就重新插回最前面
            if (dynamicContent != null && !dynamicContent.Children.Contains(_teleportWidget))
            {
                dynamicContent.Children.Insert(0, _teleportWidget);
            }

            // 更新窗口列表
            if (_teleportListBox != null)
            {
                _teleportListBox.Items.Clear();
                
                foreach (var window in _teleportedWindows)
                {
                    // DockPanel 布局：图标左、还原按钮右、标题填满剩余宽度并截断，
                    // 保证整行擑满卡片宽度（横向 StackPanel 会被长标题擑宽溢出）
                    var itemPanel = new DockPanel
                    {
                        Margin = new Thickness(3, 2, 3, 2)
                    };

                    // 图标
                    if (window.Icon != null)
                    {
                        var icon = new Image
                        {
                            Source = window.Icon,
                            Width = 16,
                            Height = 16,
                            Margin = new Thickness(0, 0, 5, 0)
                        };
                        DockPanel.SetDock(icon, Dock.Left);
                        itemPanel.Children.Add(icon);
                    }

                    // 右键菜单：还原到任务栏（行内不再放还原按钮）
                    var capturedWindow = window;
                    var restoreMenuItem = new MenuItem
                    {
                        Header = Framework.Lang.T("nativePanel.restoreToTaskbar")
                    };
                    restoreMenuItem.Click += (s, e) => RestoreWindowFromDock(capturedWindow);
                    itemPanel.ContextMenu = new ContextMenu { Items = { restoreMenuItem } };

                    // 窗口标题（填充剩余宽度，超长截断）
                    var titleText = new Emoji.Wpf.TextBlock
                    {
                        Text = window.Title,
                        FontWeight = FontWeights.Normal,
                        FontSize = 12,
                        Foreground = (Brush)FindResource("BrushTextMain"),
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    itemPanel.Children.Add(titleText);

                    // ✅ 使整个项可点击并带到前台
                    itemPanel.MouseLeftButtonUp += (s, e) =>
                    {
                        BringWindowToFront(window.Handle);
                        e.Handled = true;
                    };

                    var listBoxItem = new ListBoxItem
                    {
                        Content = itemPanel,
                        Tag = window,
                        HorizontalContentAlignment = HorizontalAlignment.Stretch
                    };
                    _teleportListBox.Items.Add(listBoxItem);
                }
            }

            _teleportWidget.Visibility = Visibility.Visible;
        }

        /// <summary>
        /// 创建瞬移窗口区卡片
        /// </summary>
        private Border CreateTeleportWidget()
        {
            var border = new Border
            {
                Margin = new Thickness(0, 0, 0, 6),
                Padding = new Thickness(3),
                CornerRadius = Services.ThemeTokens.Radius(6),
                Background = (Brush)FindResource("BrushInputBG"),
                BorderBrush = (Brush)FindResource("BrushBorder"),
                BorderThickness = new Thickness(1)
            };

            var stack = new StackPanel();

            // 标题栏
            var headerPanel = new DockPanel();
            var titleText = new Emoji.Wpf.TextBlock
            {
                Text = Framework.Lang.T("nativePanel.teleportWindow"),
                FontSize = 13,
                Foreground = (Brush)FindResource("BrushTextMain"),
                VerticalAlignment = VerticalAlignment.Center
            };

            var headerStack = new StackPanel { Orientation = Orientation.Horizontal };
            headerStack.Children.Add(titleText);

            DockPanel.SetDock(headerStack, Dock.Left);
            headerPanel.Children.Add(headerStack);

            stack.Children.Add(headerPanel);

            // 窗口列表
            _teleportListBox = new ListBox
            {
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                MaxHeight = 300
            };

            // 隐藏滚动条但保持滚动功能；横向用 Disabled 约束内容宽度，让标题截断生效
            ScrollViewer.SetVerticalScrollBarVisibility(_teleportListBox, ScrollBarVisibility.Hidden);
            ScrollViewer.SetHorizontalScrollBarVisibility(_teleportListBox, ScrollBarVisibility.Disabled);

            stack.Children.Add(_teleportListBox);
            border.Child = stack;

            return border;
        }

        /// <summary>
        /// 从 Dock 区域还原窗口：清除 WS_EX_TOOLWINDOW，恢复普通顶层窗口行为（回到任务栏/Alt+Tab）
        /// </summary>
        private void RestoreWindowFromDock(TaskbarOverlayManager.WindowInfo windowInfo)
        {
            try
            {
                IntPtr hwnd = windowInfo.Handle;

                // 从瞬移列表移除
                _teleportedWindows.RemoveAll(w => w.Handle == hwnd);

                // 清除工具窗口样式，让窗口回到任务栏
                if (NativeMethods.IsWindow(hwnd))
                {
                    long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
                    if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0)
                    {
                        exStyle &= ~NativeMethods.WS_EX_TOOLWINDOW;
                        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, exStyle);
                        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                            SetWindowPosFlags.SWP_NOMOVE | SetWindowPosFlags.SWP_NOSIZE | SetWindowPosFlags.SWP_NOZORDER |
                            SetWindowPosFlags.SWP_NOACTIVATE | SetWindowPosFlags.SWP_FRAMECHANGED);
                    }

                    // 样式变更不会触发 shell 钩子事件，任务栏不会主动重新收录；
                    // 隐藏再显示一次产生 HSHELL 事件，让任务栏/Alt+Tab 重新评估该窗口
                    if (NativeMethods.IsWindowVisible(hwnd))
                    {
                        NativeMethods.ShowWindow(hwnd, NativeMethods.SW_HIDE);
                        NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOW);
                    }
                }

                // 列表变化后同步最大化守护的启停
                EnsureTeleportMaximizeGuard();

                // 更新UI
                UpdateTeleportWidget();

                Framework.RuntimeLog.Debug($"window restored to taskbar: {hwnd}");
            }
            catch (Exception ex)
            {
                MessageBox.Show(Framework.Lang.TF("nativePanel.removeWindowFailed", ex.Message), Framework.Lang.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// 将窗口带到前台
        /// </summary>
        private void BringWindowToFront(IntPtr hwnd)
        {
            try
            {
                if (hwnd == IntPtr.Zero) return;

                // 如果窗口最小化，先恢复
                if (NativeMethods.IsIconic(hwnd))
                {
                    NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
                }

                // 将窗口带到前台
                NativeMethods.SetForegroundWindow(hwnd);
                
                // 确保窗口显示
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOW);
                
                Framework.RuntimeLog.Debug($"window brought to foreground: {hwnd}");
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"failed to bring window to foreground: {ex.Message}");
            }
        }

        #endregion
    }
}
