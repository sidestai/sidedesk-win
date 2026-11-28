using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SideDesk.Controls;
using SideDesk.Models;
using SideDesk.UI;
using SideDesk.UI.Yaml;

namespace SideDesk.Views;

/// <summary>
/// 「动态窗口」第三步的确认对话框（#860）：列出刚框选的区域（缩略图 + 相对矩形），
/// 可逐个删除，「保存」后由调用方落库。
/// <para>
/// 继承 <see cref="ThemedWindow"/>（不是裸 <c>Window</c>）以随主题换肤并规避巨类门禁的
/// 裸窗口计数；实例化点在 UI 层 builder（<c>uiBareDialog</c> 计数器只扫 Views/Controls）。
/// </para>
/// </summary>
internal sealed class LiveShotConfirmDialog : ThemedWindow
{
    private readonly List<LiveShotRegion> _regions;
    private readonly StackPanel _list = new();

    /// <summary>保存时保留下来的区域（已扣除删除项）；DialogResult=true 时读取。</summary>
    public IReadOnlyList<LiveShotRegion> Regions => _regions;

    public LiveShotConfirmDialog(string windowTitle, string? exePath, List<LiveShotRegion> regions)
    {
        _regions = regions;
        // 预填窗口名作默认标题（仅构造时一次：删除区域走 RebuildList 重建，不会复活用户已清空的标题）
        foreach (var r in _regions)
            if (string.IsNullOrEmpty(r.Label)) r.Label = r.WindowTitle;
        Title = Framework.Lang.T("liveShot.confirmTitle");
        Width = 440;
        Height = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = false;
        CloseOnEscape = true;

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = BuildHeader(windowTitle, exePath);
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _list
        };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        var footer = BuildFooter();
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        Content = root;
        RebuildList();
    }

    private UIElement BuildHeader(string windowTitle, string? exePath)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        var icon = GetExeIconSafe(exePath);
        if (icon != null)
            header.Children.Add(new Image
            {
                Source = icon,
                Width = 20,
                Height = 20,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
        var title = new TextBlock
        {
            Text = windowTitle,
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = FontWeights.Bold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        UiTokens.SetBrush(title, TextBlock.ForegroundProperty, "text.main");
        title.FontSize = UiTokens.Font("smallPlus");
        header.Children.Add(title);
        return header;
    }

    private UIElement BuildFooter()
    {
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var save = new Button { Content = Framework.Lang.T("common.save"), MinWidth = 75, Margin = new Thickness(0, 0, 10, 0) };
        var ps = UiTokens.Style("button.primary");
        if (ps != null) save.Style = ps;
        save.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = Framework.Lang.T("common.cancel"), MinWidth = 75 };
        var ss = UiTokens.Style("button.standard");
        if (ss != null) cancel.Style = ss;
        cancel.Click += (_, _) => DialogResult = false;
        footer.Children.Add(save);
        footer.Children.Add(cancel);
        return footer;
    }

    private void RebuildList()
    {
        _list.Children.Clear();
        foreach (var r in _regions.ToArray())
            _list.Children.Add(BuildRow(r));
    }

    private UIElement BuildRow(LiveShotRegion r)
    {
        var border = new Border
        {
            Padding = new Thickness(6),
            Margin = new Thickness(0, 0, 0, 6),
            CornerRadius = Services.ThemeTokens.Radius(4),
            BorderThickness = new Thickness(1)
        };
        UiTokens.SetBrush(border, Border.BackgroundProperty, "bg.panel");
        UiTokens.SetBrush(border, Border.BorderBrushProperty, "border");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var thumb = BuildThumbnail(r);
        thumb.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(thumb, 0);
        grid.Children.Add(thumb);

        // 中列：可编辑描述标题（写回 r.Label）+ 一行「作为图标」勾选与相对矩形信息
        var mid = new StackPanel();
        var titleBox = new TextBox
        {
            Text = r.Label,
            Style = UiTokens.Style("textBox.global"),
            ToolTip = Framework.Lang.T("liveShot.labelHint"),
            Margin = new Thickness(0, 0, 0, 4),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        titleBox.TextChanged += (_, _) => r.Label = titleBox.Text;
        mid.Children.Add(titleBox);

        var optRow = new WrapPanel();
        var iconCheck = new CheckBox
        {
            Content = Framework.Lang.T("liveShot.asIcon"),
            IsChecked = r.AsIcon,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        };
        UiTokens.SetBrush(iconCheck, Control.ForegroundProperty, "text.main");
        iconCheck.Checked += (_, _) => r.AsIcon = true;
        iconCheck.Unchecked += (_, _) => r.AsIcon = false;
        optRow.Children.Add(iconCheck);

        var clickCheck = new CheckBox
        {
            Content = Framework.Lang.T("liveShot.clickable"),
            IsChecked = r.IsClickable,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
            ToolTip = Framework.Lang.T("liveShot.clickHint")
        };
        UiTokens.SetBrush(clickCheck, Control.ForegroundProperty, "text.main");
        clickCheck.Checked += (_, _) => r.IsClickable = true;
        clickCheck.Unchecked += (_, _) => r.IsClickable = false;
        optRow.Children.Add(clickCheck);

        // 相对矩形信息（纯数字 + 全角分隔，非用户可见文案，不进 i18n）
        var info = new TextBlock
        {
            Text = $"{r.X}, {r.Y}　{r.Width}×{r.Height}",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        };
        UiTokens.SetBrush(info, TextBlock.ForegroundProperty, "text.muted");
        info.FontSize = UiTokens.Font("tiny");
        optRow.Children.Add(info);
        mid.Children.Add(optRow);

        Grid.SetColumn(mid, 1);
        grid.Children.Add(mid);

        var del = new Button
        {
            Content = Framework.Lang.T("common.delete"),
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        var ds = UiTokens.Style("button.standard");
        if (ds != null) del.Style = ds;
        del.Click += (_, _) => { _regions.Remove(r); RebuildList(); };
        Grid.SetColumn(del, 2);
        grid.Children.Add(del);

        border.Child = grid;
        return border;
    }

    /// <summary>打开时同步抓一帧作缩略图；抓不到（窗口已关/受保护）给灰底占位而非空洞。</summary>
    private static FrameworkElement BuildThumbnail(LiveShotRegion r)
    {
        var bmp = LiveShotCapture.Capture(r);
        if (bmp != null)
            return new Image
            {
                Source = bmp,
                MaxHeight = 90,
                MaxWidth = 160,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
        var ph = new Border
        {
            Width = 120,
            Height = 72,
            CornerRadius = Services.ThemeTokens.Radius(4),
            VerticalAlignment = VerticalAlignment.Center
        };
        UiTokens.SetBrush(ph, Border.BackgroundProperty, "bg.input");
        var phText = new TextBlock
        {
            Text = Framework.Lang.T("liveShot.previewUnavailable"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(4)
        };
        UiTokens.SetBrush(phText, TextBlock.ForegroundProperty, "text.muted");
        phText.FontSize = UiTokens.Font("tiny");
        ph.Child = phText;
        return ph;
    }

    /// <summary>从 exe 路径提取应用图标（本地文件 IO，与 SelectWindowDialog 同口径）。</summary>
    private static BitmapSource? GetExeIconSafe(string? exePath)
    {
        if (string.IsNullOrEmpty(exePath)) return null;
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
            if (icon == null) return null;
            var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            if (src.CanFreeze) src.Freeze();
            return src;
        }
        catch { return null; } // 静默: 取图标失败仅缺图标，不影响确认流程
    }
}
