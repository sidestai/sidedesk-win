using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SideDesk.Controls;
using SideDesk.Models;
using SideDesk.UI.Yaml;
using SideDesk.Views;

namespace SideDesk.UI;

/// <summary>
/// 「动态窗口」卡片的内容构建体（#860）。放在 UI 层而非 <see cref="NativeModePanel"/> 分片：
/// 面板类在巨类冻结名单里（ADR-0011 只减不增），新卡逻辑落这里，面板侧只留一行分派 + 一次包裹
/// （与 <see cref="ModuleUiCardBuilder"/> 同款先例）。
/// <para>
/// <b>刷新模型</b>：<see cref="DispatcherTimer"/> 每 10 秒抓一帧；抓取放 <c>Task.Run</c>
/// 后台线程（PrintWindow 是 SendMessage 语义，跨线程安全，且不阻塞 UI），回 UI 线程只设
/// <c>Image.Source</c>。内容 <c>Loaded</c> 启动并立即刷一次、<c>Unloaded</c> 停止——面板不可见即停，
/// 不做无谓抓取。重入用 <c>_busy</c> 挡：上一次没抓完就跳过本轮。
/// </para>
/// </summary>
internal static class LiveScreenshotCardBuilder
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(10);

    /// <summary>一行的可视引用与数据引用（刷新时按此定位 Image / 文案）。</summary>
    private sealed class RowRef
    {
        public required LiveShotRegion Region { get; init; }
        public required Image Image { get; init; }
        /// <summary>主文字：图标模式=右侧标签（状态时临时替换为状态文案）；完整模式=顶部标题（恒为标签）。</summary>
        public required TextBlock Title { get; init; }
        /// <summary>完整模式的副标题（区域信息/状态）；图标模式为 null。</summary>
        public TextBlock? Sub { get; init; }
        /// <summary>标签兜底文本（Label→窗口标题→进程名→区域信息），刷新恢复正常态时回填。</summary>
        public required string BaseText { get; init; }
        public bool AsIcon { get; init; }
    }

    /// <summary>构建卡片内容（不含外框；包裹由面板侧 WrapWidget 做）。</summary>
    internal static UIElement Build(PanelItem item, PanelCardContext ctx)
    {
        item.LiveShotItems ??= new List<LiveShotRegion>();
        if (item.LiveShotItems.Count == 0)
            return BuildEmptyTip(() => StartAddFlow(item, ctx));

        var root = new StackPanel();
        var rows = new List<RowRef>();
        foreach (var region in item.LiveShotItems)
        {
            var rowRef = BuildRow(region, item, ctx);
            rows.Add(rowRef.Ref);
            root.Children.Add(rowRef.Visual);
        }

        var busy = false;
        async void Refresh()
        {
            if (busy) return;
            busy = true;
            try
            {
                var snapshot = rows.Select(r => r.Region).ToArray();
                var results = await System.Threading.Tasks.Task.Run(() =>
                    snapshot.Select(r =>
                    {
                        bool alive = LiveShotCapture.IsAlive(r);
                        bool minimized = alive && NativeMethods.IsIconic(new IntPtr(r.Hwnd));
                        return (Alive: alive, Minimized: minimized, Bmp: alive && !minimized ? LiveShotCapture.Capture(r) : null);
                    }).ToArray());
                for (int i = 0; i < rows.Count; i++)
                    ApplyCaptureState(rows[i], results[i].Alive, results[i].Minimized, results[i].Bmp);
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Error("liveshot", ex);
            }
            finally { busy = false; }
        }

        var timer = new DispatcherTimer { Interval = RefreshInterval };
        timer.Tick += (_, _) => Refresh();
        // 看守定时器：受监控窗口被最小化后，还原但立即沉到 Z 序底（不抢焦点、不移位、不改尺寸）。
        // 使它保持非 iconic ⇒ 继续绘制 ⇒ 卡片能拿到实时帧，同时其它窗口盖在其上（贴合用户「最小化让别的到最上侧」的意图）。
        // 350ms 高频只为尽快接住「刚最小化」的瞬间；未最小化时该 Tick 仅是若干次 IsIconic 空转检查。
        var guard = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        guard.Tick += (_, _) => DemoteMinimized(item);
        root.Loaded += (_, _) => { timer.Start(); guard.Start(); Refresh(); };
        root.Unloaded += (_, _) => { timer.Stop(); guard.Stop(); };
        return root;
    }

    /// <summary>
    /// 受监控窗口若被最小化，则还原但立即沉到 Z 序底（不抢焦点、不移位、不改尺寸）。
    /// 目的：让它保持非 iconic（继续绘制 ⇒ 卡片拿实时帧），同时其它窗口盖在其上
    /// （贴合用户「最小化只是想让别的窗口到最上侧」的意图，见 #860）。
    /// </summary>
    private static void DemoteMinimized(PanelItem item)
    {
        if (item.LiveShotItems == null) return;
        foreach (var group in item.LiveShotItems.GroupBy(r => r.Hwnd))
        {
            var hwnd = new IntPtr(group.Key);
            if (!NativeMethods.IsIconic(hwnd) || !group.All(r => LiveShotCapture.IsAlive(r))) continue;
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOWNOACTIVATE);   // 还原但不抢焦点
            NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_BOTTOM, 0, 0, 0, 0,
                SetWindowPosFlags.SWP_NOMOVE | SetWindowPosFlags.SWP_NOSIZE | SetWindowPosFlags.SWP_NOACTIVATE);
        }
    }

    private static (UIElement Visual, RowRef Ref) BuildRow(LiveShotRegion region, PanelItem item, PanelCardContext ctx)
    {
        bool asIcon = region.AsIcon;
        string baseText = DisplayLabel(region);

        // 收紧内边距/行距：图标模式几乎无留白，完整模式留 4px（用户要求别浪费宽度）
        var border = new Border
        {
            Padding = new Thickness(asIcon ? 2 : 4),
            Margin = new Thickness(0, 0, 0, 4),
            CornerRadius = Services.ThemeTokens.Radius(4),
            BorderThickness = new Thickness(1)
        };
        UiTokens.SetBrush(border, Border.BackgroundProperty, "bg.panel");
        UiTokens.SetBrush(border, Border.BorderBrushProperty, "border");

        var image = new Image { Stretch = Stretch.Uniform };
        var title = new TextBlock
        {
            Text = baseText,
            TextTrimming = TextTrimming.CharacterEllipsis,
            // 未输入标题则不占位（用户要求：无标题的行不显示标题）
            Visibility = string.IsNullOrEmpty(baseText) ? Visibility.Collapsed : Visibility.Visible
        };
        UiTokens.SetBrush(title, TextBlock.ForegroundProperty, "text.main");
        title.FontSize = UiTokens.Font("small");
        TextBlock? sub = null;

        if (asIcon)
        {
            // 图标模式：小图标 + 文字，单行最省空间
            image.Width = 18;
            image.Height = 18;
            image.VerticalAlignment = VerticalAlignment.Center;
            image.Margin = new Thickness(0, 0, 4, 0);
            title.VerticalAlignment = VerticalAlignment.Center;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(image, 0); grid.Children.Add(image);
            Grid.SetColumn(title, 1); grid.Children.Add(title);
            border.Child = grid;
        }
        else
        {
            // 完整模式：一行文字 + 换行 + 图片（+ 区域信息副标题）
            title.Margin = new Thickness(0, 0, 0, 2);
            var stack = new StackPanel();
            stack.Children.Add(title);

            // 缩略图托底灰盒：抓不到帧（窗口关闭/受保护）时保留占位高度，避免行塌陷
            var imgBox = new Border
            {
                MinHeight = 48,
                CornerRadius = Services.ThemeTokens.Radius(4),
                ClipToBounds = true
            };
            UiTokens.SetBrush(imgBox, Border.BackgroundProperty, "bg.input");
            image.MaxHeight = 160;
            image.HorizontalAlignment = HorizontalAlignment.Center;
            imgBox.Child = image;
            stack.Children.Add(imgBox);

            // 副标题仅在关闭/最小化时显示状态文案；正常态折叠（不显示坐标信息，省空间）
            sub = new TextBlock { Text = "", Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            UiTokens.SetBrush(sub, TextBlock.ForegroundProperty, "text.muted");
            sub.FontSize = UiTokens.Font("tiny");
            stack.Children.Add(sub);

            border.Child = stack;
        }

        var rowRef = new RowRef { Region = region, Image = image, Title = title, Sub = sub, BaseText = baseText, AsIcon = asIcon };

        if (region.IsClickable)
        {
            image.Cursor = System.Windows.Input.Cursors.Hand;
            image.ToolTip = Framework.Lang.T("liveShot.clickHint");
            image.MouseLeftButtonUp += (_, e) =>
            {
                if (e.ChangedButton != System.Windows.Input.MouseButton.Left ||
                    image.Source is not BitmapSource bitmap) return;
                if (NativeMethods.IsIconic(new IntPtr(region.Hwnd)))
                {
                    SetStatusText(rowRef, Framework.Lang.T("liveShot.windowMinimized"));
                    return;
                }
                var displayPoint = e.GetPosition(image);
                if (!LiveShotClickMapper.TryMap(displayPoint,
                        new Size(image.ActualWidth, image.ActualHeight),
                        new Size(bitmap.PixelWidth, bitmap.PixelHeight), region, out var windowPoint))
                    return;
                if (LiveShotClickForwarder.TryForward(region, windowPoint)) return;

                Framework.RuntimeLog.Debug("liveshot", "区域点击未发送：目标窗口身份不匹配或窗口不可用");
                SetStatusText(rowRef, Framework.Lang.T("liveShot.clickFailed"));
            };
        }

        var menu = new ContextMenu();
        var refreshMi = new MenuItem { Header = Framework.Lang.T("common.refresh") };
        refreshMi.Click += (_, _) =>
        {
            bool alive = LiveShotCapture.IsAlive(region);
            bool minimized = alive && NativeMethods.IsIconic(new IntPtr(region.Hwnd));
            var bmp = alive && !minimized ? LiveShotCapture.Capture(region) : null;
            ApplyCaptureState(rowRef, alive, minimized, bmp);
        };
        var deleteMi = new MenuItem { Header = Framework.Lang.T("liveShot.deleteRegion") };
        deleteMi.Click += (_, _) =>
        {
            item.LiveShotItems?.Remove(region);
            ctx.ConfigManager?.Save();
            ctx.Refresh?.Invoke();
        };
        menu.Items.Add(refreshMi);
        menu.Items.Add(deleteMi);
        border.ContextMenu = menu;

        return (border, rowRef);
    }

    /// <summary>卡片行主文字：仅用用户输入的描述标题；未输入则为空（行上不显示标题，不回退窗口名/坐标）。</summary>
    private static string DisplayLabel(LiveShotRegion r) => r.Label?.Trim() ?? "";

    /// <summary>把一次抓取结果落到行上：关闭→清图+状态文案；最小化→保留最后一帧+状态文案；正常→上图+恢复标签。</summary>
    private static void ApplyCaptureState(RowRef row, bool alive, bool minimized, BitmapSource? bmp)
    {
        if (!alive)
        {
            row.Image.Source = null;
            SetStatusText(row, Framework.Lang.T("liveShot.windowClosed"));
        }
        else if (minimized)
        {
            // 保留最后一帧（最小化截出来是退化标题栏），仅换状态文案；看守定时器随后会还原沉底
            SetStatusText(row, Framework.Lang.T("liveShot.windowMinimized"));
        }
        else
        {
            row.Image.Source = bmp;
            row.Title.Text = row.BaseText;
            row.Image.ToolTip = row.Region.IsClickable ? Framework.Lang.T("liveShot.clickHint") : null;
            // 恢复正常态：无标题则折叠标题，副标题清空并折叠（不显示坐标信息）
            row.Title.Visibility = string.IsNullOrEmpty(row.BaseText) ? Visibility.Collapsed : Visibility.Visible;
            if (!row.AsIcon && row.Sub != null)
            {
                row.Sub.Text = "";
                row.Sub.Visibility = Visibility.Collapsed;
            }
        }
    }

    /// <summary>状态文案落点：图标模式占用主文字位（无副标题，强制展开），完整模式落副标题并展开、主文字保持标签。</summary>
    private static void SetStatusText(RowRef row, string status)
    {
        if (row.AsIcon)
        {
            row.Title.Text = status;
            row.Title.Visibility = Visibility.Visible;
        }
        else if (row.Sub != null)
        {
            row.Sub.Text = status;
            row.Sub.Visibility = Visibility.Visible;
        }
    }

    /// <summary>空态：整块可点击触发添加流程（透明背景命中整个区域，手型光标）。</summary>
    private static UIElement BuildEmptyTip(Action onAdd)
    {
        var tip = new TextBlock
        {
            Text = Framework.Lang.T("liveShot.emptyHint"),
            Background = Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 6, 2, 6),
            Opacity = 0.75
        };
        UiTokens.SetBrush(tip, TextBlock.ForegroundProperty, "text.muted");
        tip.FontSize = UiTokens.Font("small");
        tip.MouseLeftButtonUp += (_, _) => onAdd();
        return tip;
    }

    /// <summary>
    /// 添加流程（#860 四步）：选窗口 → 置前并框选 → 确认 → 落库重绘。
    /// async void 是事件驱动的顶层入口，异常自兜（RuntimeLog）不外泄。
    /// </summary>
    internal static async void StartAddFlow(PanelItem item, PanelCardContext ctx)
    {
        try
        {
            var candidates = EnumerateWindows();
            if (candidates.Count == 0)
            {
                ThemedMessageBox.Show(ctx.MainWindow, Framework.Lang.T("nativePanel.noSelectableWindowsDetected"));
                return;
            }

            var pick = new SelectWindowDialog { Owner = ctx.MainWindow, SingleSelect = true };
            pick.PopulateCandidates(candidates);
            if (pick.ShowDialog() != true || pick.SelectedWindows.Count == 0) return;
            var win = pick.SelectedWindows[0];

            // 最小化的窗口 PrintWindow 只能截到标题栏一条（#860 反馈「截图非常小」），
            // 故先 SW_RESTORE 还原再置前；还原后窗口要重排重绘，等待比单纯置前更久。
            // 用静态截图而非透明覆盖层：覆盖层对下层窗口有鼠标穿透（#860 反馈），截图对话框无此问题。
            bool restored = false;
            if (NativeMethods.IsIconic(win.Hwnd))
            {
                NativeMethods.ShowWindow(win.Hwnd, NativeMethods.SW_RESTORE);
                restored = true;
                // 等还原真正生效（IsIconic 转 false），最多 ~1s；固定延时对慢应用不够、对快应用又浪费
                for (var i = 0; i < 20 && NativeMethods.IsIconic(win.Hwnd); i++)
                    await System.Threading.Tasks.Task.Delay(50);
            }
            NativeMethods.SetForegroundWindow(win.Hwnd);
            await System.Threading.Tasks.Task.Delay(restored ? 300 : 250);

            var shot = await System.Threading.Tasks.Task.Run(() => LiveShotCapture.CaptureWindow(win.Hwnd));
            if (shot == null)
            {
                ThemedMessageBox.Show(ctx.MainWindow, Framework.Lang.T("liveShot.captureFailed"));
                return;
            }

            var picker = new RegionSelectDialog(shot, win.Title, win.Hwnd, win.ProcessName) { Owner = ctx.MainWindow };
            if (picker.ShowDialog() != true || picker.Regions.Count == 0) return;

            var confirm = new LiveShotConfirmDialog(win.Title, win.ExePath, new List<LiveShotRegion>(picker.Regions)) { Owner = ctx.MainWindow };
            if (confirm.ShowDialog() != true || confirm.Regions.Count == 0) return;

            item.LiveShotItems ??= new List<LiveShotRegion>();
            item.LiveShotItems.AddRange(confirm.Regions);
            ctx.ConfigManager?.Save();
            ctx.Refresh?.Invoke();
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Error("liveshot", ex);
        }
    }

    /// <summary>枚举可见且有标题的顶层窗口（与 QuickGroupDialogs 的选窗采窗同口径）。</summary>
    private static List<(IntPtr Hwnd, string Title, string? ExePath, string? ProcessName, string? ClassName)> EnumerateWindows()
    {
        var result = new List<(IntPtr, string, string?, string?, string?)>();
        NativeMethods.EnumWindows((hWnd, lParam) =>
        {
            if (!NativeMethods.IsWindowVisible(hWnd)) return true;
            int len = NativeMethods.GetWindowTextLength(hWnd);
            if (len <= 0) return true;
            var sb = new StringBuilder(len + 1);
            NativeMethods.GetWindowText(hWnd, sb, sb.Capacity);
            string title = sb.ToString();
            if (string.IsNullOrWhiteSpace(title)) return true;

            string? exe = null, procName = null;
            try
            {
                NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
                if (pid != 0)
                {
                    var p = Process.GetProcessById((int)pid);
                    procName = p.ProcessName;
                    try { exe = p.MainModule?.FileName; } catch { } // 静默: 32/64 位或权限受限取不到路径，仅缺图标
                }
            }
            catch { } // 静默: 进程可能已退出，取不到进程名不影响选窗

            string? className = null;
            try
            {
                var csb = new StringBuilder(256);
                NativeMethods.GetClassName(hWnd, csb, csb.Capacity);
                className = csb.ToString();
            }
            catch { } // 静默: 取类名失败不影响选窗

            result.Add((hWnd, title, exe, procName, className));
            return true;
        }, IntPtr.Zero);
        return result;
    }
}
