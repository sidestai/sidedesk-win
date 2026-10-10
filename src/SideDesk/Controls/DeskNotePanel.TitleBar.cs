using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SideDesk.UI.Yaml;

namespace SideDesk.Controls;

/// <summary>
/// 记事编辑浮窗的标题栏分片（#461）：最大化/还原按钮与「编辑/预览」模式按钮的构造 + 最大化几何。
/// 巨类冻结（ADR-0011 只减不增）——新能力进 partial 分片，不回胀主文件。
/// </summary>
public partial class DeskNotePanel
{
    private Button? _maxButton = null;
    private bool _noteMaximized;
    private Rect _noteRestoreBounds;   // 最大化前的窗口位置尺寸（还原用）

    /// <summary>构造「编辑/预览」模式按钮（自主文件迁入，行为不变）。</summary>
    private Button BuildModeButton()
    {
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
        return _modeButton;
    }

    /// <summary>构造最大化/还原按钮（#461）。图标走 UiIcons 矢量（红线 10）；悬停不加硬编码色（主题耦合棘轮中性）。</summary>
    private Button BuildMaximizeButton(ControlTemplate closeTemplate, Window dialog)
    {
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
        return _maxButton;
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
}
