using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SideDesk.Models;
using SideDesk.Windows;
using SideDesk.Controls;

namespace SideDesk.Services
{
    /// <summary>
    /// 快捷项/分组 UI 管理服务
    /// 负责构建分组UI、项按钮、拖拽排序、打开/关闭窗口等
    /// （#331：控件构建迁出到 Views/QuickGroupWidgetBuilder 与 QuickGroupPanelBuilder，
    /// 对话框迁出到 Views/QuickGroupDialogs；本服务只保留业务与窗口生命周期，
    /// 以 <see cref="Views.IQuickGroupWidgetHost"/>/<see cref="Views.IQuickGroupDialogHost"/> 供 UI 层回调。）
    /// </summary>
    public partial class QuickGroupUIService : Views.IQuickGroupWidgetHost, Views.IQuickGroupDialogHost
    {
        // ---- UI 构建与对话框（#331 从本类迁出到 Views/，经窄接口回连本服务）----
        private Views.QuickGroupWidgetBuilder? _widgetBuilder;
        private Views.QuickGroupPanelBuilder? _panelBuilder;
        private Views.QuickGroupDialogs? _dialogs;

        private Views.QuickGroupWidgetBuilder WidgetBuilder =>
            _widgetBuilder ??= new Views.QuickGroupWidgetBuilder(this);
        private Views.QuickGroupPanelBuilder PanelBuilder =>
            _panelBuilder ??= new Views.QuickGroupPanelBuilder(this, WidgetBuilder);
        private Views.QuickGroupDialogs Dlgs =>
            _dialogs ??= new Views.QuickGroupDialogs(this);

        private readonly StackPanel _container;
        private readonly Dispatcher _dispatcher;
        // #334：构造注入，替代 App 壳静态定位.ProgramRegistry 静态定位
        private readonly Models.ProgramRegistryManager _programRegistry;
        private Border? _dragIndicator;
        private readonly HashSet<IntPtr> _quickItemHandles = new();
        private readonly List<Views.ItemButtonRef> _itemButtonRefs = new();
        private DispatcherTimer? _foregroundWatcher;
        private DispatcherTimer? _longTermWatcher;

        /// <summary>
        /// 本服务实例绑定的分组 Id（1:1 面板绑定模式）。
        /// 为 null 表示未绑定特定分组（显示全部分组，拖入落到默认分组）。
        /// 用于让拖入的文件落到当前窗口/面板对应的分组，而不是永远落到默认分组。
        /// </summary>
        private string? _boundGroupId;

        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;

        /// <summary>请求主窗口作为对话框的 Owner</summary>
        public Window? OwnerWindow { get; set; }

        /// <summary>本服务所属的窗口配置（新建快捷面板时的落位窗口）</summary>
        public WindowConfig? OwnerWindowConfig { get; set; }

        /// <summary>分组被删除时触发，参数为 groupId；用于 1:1 面板绑定模式下通知上层移除 PanelItem</summary>
        public Action<string>? OnGroupDeleted { get; set; }
        /// <summary>增删项/改显示模式后请求宿主整面板重绘刷新：绑定容器与视图捕获的 contentPanel 可能因模态添加期间宿主重绘而游离，走服务自身增量会落空（#803）</summary>
        public Action? OnItemsChanged { get; set; }

        /// <summary>宿主面板是否处于编辑模式（NativeModePanel 构建 widget 时设置；绑定模式下标题栏显示移动光标）</summary>
        public bool IsEditMode { get; set; }

        /// <summary>
        /// 面板可调高包装注入点（由 NativeModePanel 设置）：接管分组卡片内的内容区（contentPanel），
        /// 返回实际放入卡片的内容（限高滚动宿主 + 编辑模式手柄），使手柄位于卡片内底部、背景连贯。
        /// </summary>
        public Func<UIElement, UIElement>? ContentResizer { get; set; }

        // ---- IQuickGroupWidgetHost / IQuickGroupDialogHost 窄接口实现 ----
        StackPanel Views.IQuickGroupWidgetHost.Container => _container;
        string? Views.IQuickGroupWidgetHost.BoundGroupId => _boundGroupId;

        public QuickGroupUIService(StackPanel container, Models.ProgramRegistryManager programRegistry)
        {
            _container = container;
            _dispatcher = container.Dispatcher;
            _programRegistry = programRegistry;
            // 构建时间戳埋点：日志里一眼确认跑的是哪个二进制（排除旧 exe 被文件锁挡住未更新的假验证）
            LogDebug($"service start: build={BuildStamp()} instance=0x{GetHashCode():X}");
        }

        /// <summary>当前程序集的构建（写入）时间，用于诊断日志标识二进制版本</summary>
        private static string BuildStamp()
        {
            try
            {
                var path = System.Reflection.Assembly.GetExecutingAssembly().Location;
                return System.IO.File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm:ss");
            }
            catch { return "unknown"; }
        }

        #region Public API

        /// <summary>加载所有分组到 UI</summary>
        public void LoadGroups()
        {
            LogDebug("rebuild: LoadGroups");
            // 分组已改为面板自有数据：绑定模式只渲染本面板的分组，
            // 避免把其他窗口/面板的快捷面板误渲染进当前容器
            if (!string.IsNullOrEmpty(_boundGroupId))
            {
                LoadSingleGroup(_boundGroupId);
                return;
            }
            _boundGroupId = null;
            _container.Children.Clear();
            _itemButtonRefs.Clear();
            var groups = Composition.AppContainer.Resolve<QuickGroupService>().GetAll();
            foreach (var group in groups)
            {
                _container.Children.Add(PanelBuilder.BuildGroupPanel(group));
            }

            // 配置容器接受拖放
            _container.AllowDrop = true;
            _dragIndicator = Views.QuickGroupPanelBuilder.CreateDragIndicator();
            _container.DragOver += GroupContainer_DragOver;
            _container.DragLeave += (s, ev) => HideDragIndicator();
            _container.Drop += GroupContainer_Drop;

            EnsureForegroundWatcher();
            EnsureLongTermWatcher();
        }

        /// <summary>仅加载指定分组到 UI（1:1 面板绑定模式）</summary>
        public void LoadSingleGroup(string groupId)
        {
            LogDebug($"rebuild: LoadSingleGroup {groupId}");
            _boundGroupId = groupId;
            _container.Children.Clear();
            _itemButtonRefs.Clear();
            var group = Composition.AppContainer.Resolve<QuickGroupService>().GetAll().FirstOrDefault(g => g.Id == groupId);
            if (group != null)
            {
                _container.Children.Add(PanelBuilder.BuildGroupPanel(group));
            }

            // 配置容器接受拖放
            _container.AllowDrop = true;
            _dragIndicator = Views.QuickGroupPanelBuilder.CreateDragIndicator();
            _container.DragOver += GroupContainer_DragOver;
            _container.DragLeave += (s, ev) => HideDragIndicator();
            _container.Drop += GroupContainer_Drop;

            EnsureForegroundWatcher();
            EnsureLongTermWatcher();
        }

        /// <summary>显示添加分组对话框（#331：实现体在 Views/QuickGroupDialogs.Groups）</summary>
        public void ShowAddGroupDialog() => Dlgs.ShowAddGroupDialog();

        /// <summary>编辑快捷组对话框（IQuickGroupWidgetHost 回调入口）</summary>
        public void ShowEditGroupDialog(QuickGroup group) => Dlgs.ShowEditGroupDialog(group);

        /// <summary>弹出「+」菜单（添加分组/程序/网址/窗口）</summary>
        public void ShowAddMenu(Button target) => Dlgs.ShowAddMenu(target);

        /// <summary>弹出快捷添加菜单（网页/程序/窗口）</summary>
        public void ShowAddShortcutMenu(UIElement target) => Dlgs.ShowAddShortcutMenu(target);

        /// <summary>弹出快捷添加菜单（网页/程序/窗口），添加到指定分组</summary>
        public void ShowAddShortcutMenuForGroup(UIElement target, string groupId) => Dlgs.ShowAddShortcutMenuForGroup(target, groupId);

        /// <summary>弹出分组名称输入对话框，创建分组并返回 groupId；取消返回 null</summary>
        public string ShowCreateGroupDialog() => Dlgs.ShowCreateGroupDialog();

        /// <summary>编辑计时器对话框（IQuickGroupWidgetHost 回调入口）</summary>
        public void ShowEditTimerDialog(TimerItem timer, PanelItem panel) => Dlgs.ShowEditTimerDialog(timer, panel);

        /// <summary>新增/编辑项对话框（IQuickGroupWidgetHost 回调入口）</summary>
        public void ShowEditItemDialog(QuickItem item, string groupId, Button btn) => Dlgs.ShowEditItemDialog(item, groupId, btn);

        /// <summary>新增快捷项对话框（IQuickGroupWidgetHost 回调入口）</summary>
        public void ShowAddItemDialog(string groupId, UniformGrid? contentPanel, string? presetType) => Dlgs.ShowAddItemDialog(groupId, contentPanel, presetType);

        /// <summary>挑选窗口对话框（IQuickGroupWidgetHost 回调入口）</summary>
        public void ShowPickWindowDialog(string? groupId) => Dlgs.ShowPickWindowDialog(groupId);

        /// 退出时是否关闭快捷窗口（App.CloseAll 弹窗后设置）：
        /// true=全部关闭（含任务栏可见项），false=全部保留，null=旧行为（仅关非任务栏窗口，未经弹窗的退出路径）。
        /// 长期窗口是接管的既有外部窗口，非 SideDesk 打开，任何情况下都不在退出时关闭。
        /// </summary>
        public static bool? ExitCloseQuickWindows { get; set; }

        /// <summary>停止所有定时器和清理资源</summary>
        public void Shutdown()
        {
            _foregroundWatcher?.Stop();
            _longTermWatcher?.Stop();

            // 保存分组
            try { Composition.AppContainer.Resolve<QuickGroupService>().RemoveTransientWindowItems(); } catch { }
            Composition.AppContainer.Resolve<QuickGroupService>().Save();

            // 收集不关闭的句柄：长期窗口永远保留；未经弹窗确认时（null）沿用旧行为保留任务栏可见窗口
            var preserveHandles = new HashSet<IntPtr>();
            try
            {
                foreach (var grp in Composition.AppContainer.Resolve<QuickGroupService>().GetAll())
                {
                    if (grp?.Items == null) continue;
                    foreach (var it in grp.Items)
                    {
                        if (it == null || it.WindowHandle == IntPtr.Zero) continue;
                        if (it.IsLongTermWindow)
                            preserveHandles.Add(it.WindowHandle);
                        else if (ExitCloseQuickWindows == null && it.ShowInTaskbar)
                            preserveHandles.Add(it.WindowHandle);
                    }
                }
            }
            catch { }

            // 用户选择「不关闭直接退出」时跳过关窗；否则关闭未被保留的存活窗口
            if (ExitCloseQuickWindows != false)
            {
                foreach (var handle in _quickItemHandles)
                {
                    if (preserveHandles.Contains(handle)) continue;
                    if (NativeMethods.IsWindow(handle))
                    {
                        NativeMethods.SendMessage(handle, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                    }
                }
            }
            _quickItemHandles.Clear();
        }

        /// <summary>
        /// 仅停止后台监视计时器（不关闭任何窗口）。
        /// 用于面板重新渲染/窗口切换时释放旧服务实例的计时器，避免定时器泄漏，
        /// 也避免旧实例继续被拖放路由引用。
        /// </summary>
        public void StopWatchers()
        {
            _foregroundWatcher?.Stop();
            _foregroundWatcher = null;
            _longTermWatcher?.Stop();
            _longTermWatcher = null;
        }

        /// <summary>处理文件/URL 拖入</summary>
        public void HandleDrop(DragEventArgs e)
        {
            if (e.Data.GetDataPresent("QuickGroupId")) return; // 内部拖拽不处理

            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
                // 优先写入本面板绑定的分组；未绑定时才落到默认分组
                string groupId = _boundGroupId ?? Composition.AppContainer.Resolve<QuickGroupService>().GetOrCreateDefaultGroup();
                foreach (string file in files)
                {
                    var item = new QuickItem
                    {
                        Name = Path.GetFileNameWithoutExtension(file),
                        Type = "program",
                        Target = file,
                        UseAppMode = false
                    };
                    Composition.AppContainer.Resolve<QuickGroupService>().AddItem(groupId, item);
                }
                Composition.AppContainer.Resolve<QuickGroupService>().Save();
                RefreshAfterDrop();
            }
            else if (e.Data.GetDataPresent(DataFormats.UnicodeText))
            {
                string text = (string)e.Data.GetData(DataFormats.UnicodeText);
                if (text.StartsWith("http://") || text.StartsWith("https://"))
                {
                    string groupId = _boundGroupId ?? Composition.AppContainer.Resolve<QuickGroupService>().GetOrCreateDefaultGroup();
                    var item = new QuickItem
                    {
                        Name = text.Length > 30 ? text.Substring(0, 30) + "..." : text,
                        Type = "url",
                        Target = text,
                        UseAppMode = true
                    };
                    Composition.AppContainer.Resolve<QuickGroupService>().AddItem(groupId, item);
                    Composition.AppContainer.Resolve<QuickGroupService>().Save();
                    RefreshAfterDrop();
                }
            }
            e.Handled = true;
        }

        /// <summary>处理 DragOver</summary>
        public void HandleDragOver(DragEventArgs e)
        {
            if (e.Data.GetDataPresent("QuickGroupId")) return;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }

        /// <summary>
        /// 拖入完成后刷新 UI：保持与当前绑定模式一致，
        /// 避免 1:1 绑定面板调用 LoadGroups 后错误地显示全部分组。
        /// </summary>
        private void RefreshAfterDrop()
        {
            if (_boundGroupId != null)
                LoadSingleGroup(_boundGroupId);
            else
                LoadGroups();
        }

        #endregion



        #region Item Actions

        private void OpenQuickItem(QuickItem item)
        {
            try
            {
                // 自愈：面板重建/窗口切换可能停掉本实例的前台监视计时器（StopWatchers），
                // 导致「切换到已有窗口」后高亮不刷新；每次打开项时幂等重启
                EnsureForegroundWatcher();

                if (item.Type == "advanced")
                {
                    _ = AdvancedActionService.ExecuteAsync(item);
                    return;
                }

                if (TryActivateExistingWindow(item))
                {
                    // 激活后前台切换需要一点时间生效：延迟补刷高亮，不单纯依赖 700ms 计时器
                    ScheduleHighlightRefresh();
                    return;
                }

                if (item.Type == "program")
                {
                    var psi = new ProcessStartInfo();
                    string target = item.Target ?? "";
                    int spaceIdx = target.IndexOf(' ');
                    if (spaceIdx > 0 && !File.Exists(target))
                    {
                        psi.FileName = target.Substring(0, spaceIdx);
                        psi.Arguments = target.Substring(spaceIdx + 1);
                    }
                    else
                    {
                        psi.FileName = target;
                    }
                    if (!string.IsNullOrEmpty(item.LaunchArgs))
                    {
                        psi.Arguments = string.IsNullOrEmpty(psi.Arguments)
                            ? item.LaunchArgs
                            : psi.Arguments + " " + item.LaunchArgs;
                    }
                    psi.UseShellExecute = true;
                    var proc = Process.Start(psi);
                    if (proc != null) TrackProcessMainWindow(item, proc);
                }
                else
                {
                    // URL
                    LogDebug($"open url: item={item.Name} target={item.Target} appMode={item.UseAppMode} builtin={item.UseBuiltinBrowser} browserId={item.BrowserId} profileId={item.ProfileId} exeId={item.BrowserExeId} legacyProfileId={item.BrowserProfileId}");

                    // 内置 WebView2 弹窗打开（#57）：页内悬浮复制/分享按钮，不走外部浏览器链路
                    if (item.UseBuiltinBrowser)
                    {
                        var popup = new Windows.WebViewWindow(item.Target, item.Name, enableFloatBar: true);
                        popup.Show();
                        return;
                    }
                    // 优先检查 ProgramRegistry 浏览器配置
                    if (!string.IsNullOrEmpty(item.BrowserId))
                    {
                        var browser = _programRegistry.GetBrowserById(item.BrowserId);
                        if (browser != null && File.Exists(browser.ExePath))
                        {
                            string args = item.Target ?? "";
                            string regProfileArgs = "";

                            if (!string.IsNullOrEmpty(item.ProfileId))
                            {
                                var profile = _programRegistry.GetProfileById(item.BrowserId, item.ProfileId);
                                if (profile != null && !string.IsNullOrEmpty(profile.Directory))
                                {
                                    regProfileArgs = $" --user-data-dir=\"{profile.Directory}\"";
                                }
                            }

                            if (item.UseAppMode)
                            {
                                args = $"--app={item.Target}" + regProfileArgs;
                            }
                            else
                            {
                                // 非 App 模式：必须加 --new-window 强制新窗口打开，避免命中已运行浏览器的现有标签/窗口
                                args = BuildNewWindowFlag(browser.ExePath) + " " + (item.Target ?? "") + regProfileArgs;
                            }

                            LaunchBrowserAndTrack(item, browser.ExePath, args);
                            return;
                        }
                    }

                    // 回退到原有 BrowserProfileManager 逻辑
                    string? browserExe = null;
                    var exeEntry = Composition.AppContainer.Resolve<BrowserProfileService>().GetExeById(item.BrowserExeId);
                    if (exeEntry != null && !string.IsNullOrEmpty(exeEntry.ExePath))
                        browserExe = exeEntry.ExePath;

                    bool hasProfile = false;
                    string profileArgs = "";
                    var profileEntry = Composition.AppContainer.Resolve<BrowserProfileService>().GetProfileById(item.BrowserProfileId);
                    if (profileEntry != null && !string.IsNullOrEmpty(profileEntry.UserDataDir))
                    {
                        hasProfile = true;
                        profileArgs = $" --user-data-dir=\"{profileEntry.UserDataDir}\"";
                    }

                    // 需要用特定浏览器启动的情况：App模式 或 指定了profile
                    bool needSpecificBrowser = item.UseAppMode || hasProfile;

                    if (needSpecificBrowser)
                    {
                        // 确定浏览器完整路径
                        if (string.IsNullOrEmpty(browserExe))
                            browserExe = FindEdgePath();

                        if (string.IsNullOrEmpty(browserExe))
                        {
                            // 找不到浏览器，回退到系统默认浏览器（无法支持app模式和profile）
                            LaunchWithSystemDefaultBrowser(item, forceNewWindow: !item.UseAppMode);
                            return;
                        }

                        string args = item.UseAppMode
                            ? $"--app={item.Target}"
                            : BuildNewWindowFlag(browserExe) + " " + (item.Target ?? "");
                        args += profileArgs;

                        LaunchBrowserAndTrack(item, browserExe, args);
                    }
                    else
                    {
                        // 普通模式：使用系统默认浏览器
                        if (!string.IsNullOrEmpty(browserExe))
                        {
                            // 用户指定了浏览器exe（非 App 模式必须加 --new-window）
                            LaunchBrowserAndTrack(item, browserExe, BuildNewWindowFlag(browserExe) + " " + (item.Target ?? ""));
                        }
                        else
                        {
                            // 使用系统默认浏览器（非 App 模式必须加 --new-window，需先解析出默认浏览器 exe）
                            LaunchWithSystemDefaultBrowser(item, forceNewWindow: true);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(Framework.Lang.TF("nativePanel.failedToOpen", ex.Message), Framework.Lang.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static string? FindEdgePath()
        {
            var paths = new[]
            {
                @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Edge\Application\msedge.exe")
            };
            return paths.FirstOrDefault(File.Exists);
        }

        /// <summary>非 App 模式强制新窗口打开 URL 的命令行标志：Chromium 系用 --new-window，Firefox 系用 -new-window</summary>
        private static string BuildNewWindowFlag(string? browserExePath)
        {
            if (!string.IsNullOrEmpty(browserExePath))
            {
                var name = Path.GetFileNameWithoutExtension(browserExePath).ToLowerInvariant();
                if (name == "firefox" || name == "waterfox" || name == "librewolf") return "-new-window";
            }
            return "--new-window";
        }

        /// <summary>使用系统默认浏览器打开 URL；forceNewWindow=true 时先解析默认浏览器 exe 再传 --new-window，解析失败才回退到 UseShellExecute。
        /// 同时后台轮询回填 item.WindowHandle，保证前台窗口高亮（黄色边框）在默认浏览器路径下也能生效。</summary>
        private void LaunchWithSystemDefaultBrowser(QuickItem item, bool forceNewWindow)
        {
            var url = item.Target ?? "";
            if (forceNewWindow)
            {
                var defaultExe = DataPollingService.FindDefaultBrowserExe();
                if (!string.IsNullOrEmpty(defaultExe) && File.Exists(defaultExe))
                {
                    LaunchBrowserAndTrack(item, defaultExe, BuildNewWindowFlag(defaultExe) + " " + url, useShellExecute: false);
                    return;
                }
            }
            // 解析失败兜底：UseShellExecute 无法传 --new-window 也拿不到具体浏览器 exe，无法跟踪窗口
            LogDebug($"open fallback shell-execute: item={item.Name} url={url}");
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }

        /// <summary>启动浏览器并后台追踪「启动后新增」的窗口句柄回填到 item.WindowHandle。
        /// 启动前先快照同进程已有窗口：轮询只认快照之外新出现的窗口，
        /// 避免新窗口创建延迟期间把用户自开的同浏览器窗口误绑定到本项（多开同浏览器场景的黄色边框错位根因）。</summary>
        private void LaunchBrowserAndTrack(QuickItem item, string exePath, string args, bool useShellExecute = true)
        {
            string pName = Path.GetFileNameWithoutExtension(exePath);
            var before = WindowFinder.SnapshotWindows(pName);
            LogDebug($"launch: item={item.Name} exe={exePath} args={args} preSnapshot={before.Count}");
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = args,
                UseShellExecute = useShellExecute
            };
            Process.Start(psi);

            Task.Run(async () =>
            {
                IntPtr foundHandle = IntPtr.Zero;
                int attempts = 0;
                while (foundHandle == IntPtr.Zero && attempts < 20)
                {
                    await Task.Delay(500);
                    attempts++;
                    foundHandle = WindowFinder.FindNewWindow(pName, _quickItemHandles, before);
                }
                LogDebug($"track: item={item.Name} attempts={attempts} handle=0x{foundHandle.ToInt64():X} title={GetWindowTitle(foundHandle)}");
                if (foundHandle != IntPtr.Zero)
                {
                    await _dispatcher.InvokeAsync(() =>
                    {
                        item.WindowHandle = foundHandle;
                        _quickItemHandles.Add(foundHandle);
                        ApplyTaskbarVisibility(item);
                        ApplyTopmostIfPossible(item);
                        try { RefreshActiveHighlight(); } catch { }
                    });
                    ScheduleHighlightRefresh();
                }
            });
        }

        /// <summary>诊断日志：写入 %LocalAppData%\SideDesk\Logs\quickitem-debug.log，用于排查前台高亮/窗口绑定问题</summary>
        private static void LogDebug(string message)
        {
            try
            {
                var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDesk", "Logs");
                if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
                File.AppendAllText(Path.Combine(folder, "quickitem-debug.log"),
                    $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}");
            }
            catch { }
        }

        /// <summary>取顶层窗口标题（诊断日志用，失败返回空串）</summary>
        private static string GetWindowTitle(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return "";
            try
            {
                int len = NativeMethods.GetWindowTextLength(hWnd);
                if (len <= 0) return "";
                var sb = new StringBuilder(len + 1);
                NativeMethods.GetWindowText(hWnd, sb, sb.Capacity);
                return sb.ToString();
            }
            catch { return ""; }
        }

        private bool TryActivateExistingWindow(QuickItem item)
        {
            if (item.WindowHandle == IntPtr.Zero) return false;
            var handle = item.WindowHandle;
            if (!NativeMethods.IsWindow(handle))
            {
                _quickItemHandles.Remove(handle);
                item.WindowHandle = IntPtr.Zero;
                return false;
            }
            try
            {
                bool iconic = NativeMethods.IsIconic(handle);
                if (iconic)
                    NativeMethods.ShowWindow(handle, NativeMethods.SW_RESTORE);
                bool ok = NativeMethods.SetForegroundWindow(handle);
                ApplyTopmostIfPossible(item);
                LogDebug($"activate: item={item.Name} handle=0x{handle.ToInt64():X} iconic={iconic} setFg={ok} fgAfter=0x{NativeMethods.GetForegroundWindow().ToInt64():X}");
            }
            catch { }
            return true;
        }

        /// <summary>激活/启动后延迟补刷前台高亮：前台切换生效有延迟，且监视计时器可能已停，多档延迟确保黄框跟上</summary>
        private void ScheduleHighlightRefresh()
        {
            Task.Run(async () =>
            {
                foreach (var ms in new[] { 200, 600, 1200 })
                {
                    await Task.Delay(ms);
                    try { await _dispatcher.InvokeAsync(() => RefreshActiveHighlight()); }
                    catch { }
                }
            });
        }

        private void TrackProcessMainWindow(QuickItem item, Process proc)
        {
            Task.Run(async () =>
            {
                IntPtr handle = IntPtr.Zero;
                int attempts = 0;
                while (handle == IntPtr.Zero && attempts < 30)
                {
                    await Task.Delay(500);
                    attempts++;
                    try
                    {
                        if (proc.HasExited) break;
                        proc.Refresh();
                        if (proc.MainWindowHandle != IntPtr.Zero)
                            handle = proc.MainWindowHandle;
                    }
                    catch { break; }
                }
                if (handle != IntPtr.Zero)
                {
                    await _dispatcher.InvokeAsync(() =>
                    {
                        item.WindowHandle = handle;
                        _quickItemHandles.Add(handle);
                        ApplyTaskbarVisibility(item);
                        ApplyTopmostIfPossible(item);
                    });
                }
            });
        }

        private void CloseItemWindow(QuickItem item)
        {
            if (item.WindowHandle == IntPtr.Zero) return;
            var handle = item.WindowHandle;
            try
            {
                if (NativeMethods.IsWindow(handle))
                    NativeMethods.SendMessage(handle, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            }
            catch { }
            _quickItemHandles.Remove(handle);
            item.WindowHandle = IntPtr.Zero;
        }

        private void ApplyTaskbarVisibility(QuickItem item)
        {
            if (item.WindowHandle == IntPtr.Zero || !NativeMethods.IsWindow(item.WindowHandle)) return;
            try
            {
                var taskbarList = (NativeMethods.ITaskbarList)Activator.CreateInstance(
                    Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11d0-958A-006097C9A090"))!)!;
                taskbarList.HrInit();
                if (item.ShowInTaskbar)
                    taskbarList.AddTab(item.WindowHandle);
                else
                    taskbarList.DeleteTab(item.WindowHandle);
                Marshal.ReleaseComObject(taskbarList);
            }
            catch { }
        }

        private void ApplyTopmostIfPossible(QuickItem item)
        {
            if (item.WindowHandle == IntPtr.Zero || !NativeMethods.IsWindow(item.WindowHandle)) return;
            try
            {
                IntPtr flag = item.AlwaysOnTop ? HWND_TOPMOST : HWND_NOTOPMOST;
                NativeMethods.SetWindowPos(item.WindowHandle, flag, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
            catch { }
        }

        #endregion



        #region IQuickGroupWidgetHost / IQuickGroupDialogHost 实现

        // 双接口共用成员用 public 隐式实现（签名一致，一份方法体服务两个契约）
        /// <summary>增量增删项后刷新分组标题栏计数</summary>
        public void UpdateGroupTitleCount(string groupId) => PanelBuilder.UpdateGroupTitleCount(groupId);

        /// <summary>将新增快捷项刷新到 UI（宿主接管刷新优先：捕获的 contentPanel 可能已游离，#803）</summary>
        public void AddNewItemToUI(QuickItem newItem, string groupId, UniformGrid? contentPanel) => NotifyOrRebuild(() => PanelBuilder.AddNewItemToUI(newItem, groupId, contentPanel));

        /// <summary>将新建分组追加到 UI</summary>
        public void AddGroupToUI(QuickGroup group) => _container.Children.Add(PanelBuilder.BuildGroupPanel(group));

        /// <summary>重建当前分组视图（显示模式切换、增删项后使用）</summary>
        public void RefreshGroupView() => NotifyOrRebuild(() => { if (!string.IsNullOrEmpty(_boundGroupId)) LoadSingleGroup(_boundGroupId); else LoadGroups(); });

        private void NotifyOrRebuild(Action rebuild) { if (OnItemsChanged != null) OnItemsChanged(); else rebuild(); }   // 宿主接管则整面板重绘，绕开游离捕获（#803）

        /// <summary>项内容渲染（委托控件构建器）</summary>
        public object BuildItemContent(QuickItem item, HorizontalAlignment align) => WidgetBuilder.BuildItemContent(item, align);

        // 以下成员只在单一接口上，显式实现避免扩大公共面
        /// <summary>打开快捷项窗口</summary>
        void Views.IQuickGroupWidgetHost.OpenQuickItem(QuickItem item) => OpenQuickItem(item);

        /// <summary>关闭快捷项窗口</summary>
        void Views.IQuickGroupWidgetHost.CloseItemWindow(QuickItem item) => CloseItemWindow(item);

        /// <summary>按项设置置顶</summary>
        void Views.IQuickGroupWidgetHost.ApplyTopmostIfPossible(QuickItem item) => ApplyTopmostIfPossible(item);

        /// <summary>按项设置任务栏可见性</summary>
        void Views.IQuickGroupWidgetHost.ApplyTaskbarVisibility(QuickItem item) => ApplyTaskbarVisibility(item);

        /// <summary>计时结束累计到日记录（业务留在服务层）</summary>
        void Views.IQuickGroupWidgetHost.AccumulateToDailyRecord(TimerItem timer) => AccumulateToDailyRecord(timer);

        /// <summary>分组被删除的宿主通知</summary>
        void Views.IQuickGroupWidgetHost.NotifyGroupDeleted(string groupId) => OnGroupDeleted?.Invoke(groupId);

        /// <summary>切换分组显示模式并重建视图</summary>
        void Views.IQuickGroupWidgetHost.SetDisplayMode(QuickGroup group, string mode) => SetDisplayMode(group, mode);

        /// <summary>平铺分组下的窗口</summary>
        void Views.IQuickGroupWidgetHost.TileGroupWindows(QuickGroup group) => TileGroupWindows(group);

        /// <summary>分享快捷组卡片</summary>
        void Views.IQuickGroupWidgetHost.ShareGroup(QuickGroup group) => ShareGroup_Click(group);

        /// <summary>登记快捷项按钮引用（前台高亮用）</summary>
        void Views.IQuickGroupWidgetHost.RegisterItemButton(Views.ItemButtonRef r) => _itemButtonRefs.Add(r);

        /// <summary>移除某快捷项的全部按钮引用</summary>
        void Views.IQuickGroupWidgetHost.RemoveItemButtons(QuickItem item) => _itemButtonRefs.RemoveAll(r => r.Item == item);

        /// <summary>按按钮查引用</summary>
        Views.ItemButtonRef? Views.IQuickGroupWidgetHost.FindItemButtonRef(Button btn) => _itemButtonRefs.FirstOrDefault(r => r.Button == btn);

        /// <summary>登记快捷项窗口句柄（选窗口对话框用）</summary>
        void Views.IQuickGroupDialogHost.TrackWindowHandle(IntPtr hwnd) => _quickItemHandles.Add(hwnd);

        #endregion

        #region 业务实现（留在服务层的原 UI 分片残余）

        /// <summary>切换分组显示模式并重建视图。</summary>
        private void SetDisplayMode(QuickGroup group, string mode)
        {
            group.DisplayMode = mode;
            Composition.AppContainer.Resolve<QuickGroupService>().UpdateGroup(group);
            Composition.AppContainer.Resolve<QuickGroupService>().Save();
            RefreshGroupView();
        }

        /// <summary>分享快捷组卡片（item 级分享）：确保卡片已同步后弹出创建分享对话框。
        /// 与 NativeModePanel.ShareModule_Click 逻辑一致，复用 ThemedMessageBox.ShowCreateShareDialog。</summary>
        private async void ShareGroup_Click(QuickGroup group)
        {
            var panel = group.Panel;
            var barServerId = OwnerWindowConfig?.ServerId;

            // 卡片还没有 ServerId：先确保窗口已同步，再创建卡片 ServerId
            if (string.IsNullOrEmpty(panel.ServerId))
            {
                if (string.IsNullOrEmpty(barServerId))
                {
                    MessageBox.Show(Framework.Lang.T("nativePanel.windowNotSynced"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                var newId = await Composition.AppContainer.Resolve<CloudSyncService>().EnsureItemServerIdAsync(panel, barServerId);
                if (string.IsNullOrEmpty(newId))
                {
                    MessageBox.Show(Framework.Lang.T("nativePanel.moduleSyncFailedCannot"), Framework.Lang.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            ThemedMessageBox.ShowCreateShareDialog(OwnerWindow, barServerId!, panel.ServerId, Framework.Lang.T("nativePanel.shareModule"));
        }

        /// <summary>计时结束累计到当日记录（#340 契约统一：实现已在 TimerItem，此处仅委托）</summary>
        private void AccumulateToDailyRecord(TimerItem timer) => timer.AccumulateToDailyRecord();

        #endregion
    }
}
