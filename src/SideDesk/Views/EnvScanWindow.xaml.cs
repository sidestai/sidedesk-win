using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Services;

namespace SideDesk.Views;

/// <summary>
/// AI 环境体检窗口（#61）：硬件摘要 + 工具探测结果（✓/✗ 分组），一键复制纯文本报告。
/// 数据全部来自 EnvScanService；本类只做渲染与交互。
/// </summary>
public partial class EnvScanWindow : Window
{
    private EnvScanService.HardwareInfo? _hw;
    private List<EnvScanService.ToolResult> _tools = new();

    public EnvScanWindow()
    {
        InitializeComponent();
        SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(this);
        Loaded += async (_, _) => await RunScanAsync();
    }

    private async Task RunScanAsync()
    {
        statusText.Text = Framework.Lang.T("aienv.scanning");
        rescanBtn.IsEnabled = false;
        try
        {
            var hwTask = EnvScanService.ScanHardwareAsync();
            var toolsTask = EnvScanService.ScanToolsAsync();
            _hw = await hwTask;
            _tools = await toolsTask;
            RenderHardware(_hw);
            RenderTools(_tools);
            statusText.Text = Framework.Lang.TF("aienv.summary",
                _tools.Count(t => t.Found), _tools.Count);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Info("[EnvScan] scan failed: " + ex.Message);
            statusText.Text = Framework.Lang.T("aienv.scanFailed");
        }
        finally { rescanBtn.IsEnabled = true; }
    }

    /// <summary>硬件摘要：行格式与报告生成器共用同一组 i18n 键，保证窗口与复制文本一致。</summary>
    private void RenderHardware(EnvScanService.HardwareInfo hw)
    {
        var T = Framework.Lang.T;
        var TF = Framework.Lang.TF;
        hardwarePanel.Children.Clear();
        hardwarePanel.Children.Add(Line(TF("aienv.report.cpu", hw.CpuName ?? T("common.unknown"),
            hw.CpuCores, hw.CpuThreads), bold: true));
        hardwarePanel.Children.Add(Line(TF("aienv.report.mem",
            GB(hw.RamTotalBytes), GB(hw.RamAvailableBytes))));
        hardwarePanel.Children.Add(Line(TF("aienv.report.disk", GB(hw.SystemDiskFreeBytes))));
        if (hw.Gpus.Count == 0)
            hardwarePanel.Children.Add(Line(T("aienv.report.gpuNone")));
        foreach (var g in hw.Gpus)
        {
            var vram = g.VramBytes > 0 ? GB(g.VramBytes) : T("common.unknown");
            if (!g.VramExact && g.VramBytes > 0) vram = TF("aienv.report.estimate", vram);
            hardwarePanel.Children.Add(Line(TF("aienv.report.gpu", g.Name, vram,
                string.IsNullOrEmpty(g.DriverVersion) ? T("common.unknown") : g.DriverVersion!)));
        }
    }

    private void RenderTools(List<EnvScanService.ToolResult> tools)
    {
        var T = Framework.Lang.T;
        var TF = Framework.Lang.TF;
        toolsPanel.Children.Clear();
        foreach (var (cat, sectionKey) in new[]
                 { ("agent", "aienv.report.sectionAgent"), ("runtime", "aienv.report.sectionRuntime"), ("dep", "aienv.report.sectionDep") })
        {
            toolsPanel.Children.Add(Line(T(sectionKey), bold: true, marginTop: 8));
            foreach (var t in tools.Where(t => t.Category == cat))
            {
                var line = t.GuiFragment != null
                    ? (t.Found
                        ? TF("aienv.report.foundGui", t.Name, t.Version ?? "", t.GuiFragment)
                        : TF("aienv.report.missingGui", t.Name, t.GuiFragment))
                    : (t.Found
                        ? TF("aienv.report.found", t.Name, t.Version ?? "")
                        : TF("aienv.report.missing", t.Name));
                toolsPanel.Children.Add(Line(line.Trim(), muted: !t.Found));
            }
        }
    }

    private async void Rescan_Click(object sender, RoutedEventArgs e) => await RunScanAsync();

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_hw == null) return;
        try
        {
            Clipboard.SetText(EnvScanService.BuildReport(_hw, _tools));
            statusText.Text = Framework.Lang.T("aienv.reportCopied");
        }
        catch { /* 剪贴板被占用：不弹错误，状态行保持 */ }
    }

    private static TextBlock Line(string text, bool bold = false, bool muted = false, int marginTop = 4) => new()
    {
        Text = text,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = muted
            ? (System.Windows.Media.Brush)Application.Current.FindResource("BrushTextMuted")
            : (System.Windows.Media.Brush)Application.Current.FindResource("BrushTextMain"),
        FontSize = 12,
        Margin = new Thickness(0, marginTop, 0, 0),
        TextWrapping = TextWrapping.Wrap,
    };

    private static string GB(long bytes) => bytes > 0 ? $"{bytes / 1024.0 / 1024 / 1024:F1} GB" : "0";
}
