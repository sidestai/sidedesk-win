using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using SideDesk.Framework;
using SideDesk.Services;

namespace SideDesk.ViewModels;

/// <summary>
/// AI 环境体检窗口（#61）的 ViewModel：硬件摘要 + 工具探测结果 + 一键复制报告。
/// <para>
/// 数据来源于 <see cref="EnvScanService"/>，本类不碰 UI 元素；
/// 扫描与剪贴板经构造参数注入，便于脱离 WPF / 真实硬件做单测。
/// </para>
/// </summary>
public sealed class EnvScanViewModel : ViewModelBase
{
    private readonly Func<Task<EnvScanService.HardwareInfo>> _scanHardware;
    private readonly Func<Task<List<EnvScanService.ToolResult>>> _scanTools;
    private readonly Action<string> _copyToClipboard;

    private EnvScanService.HardwareInfo? _hardware;
    private List<EnvScanService.ToolResult> _tools = new();
    private string _statusText;
    private bool _isScanning;

    /// <param name="scanHardware">硬件扫描；默认用 <see cref="EnvScanService.ScanHardwareAsync"/></param>
    /// <param name="scanTools">工具探测；默认用 <see cref="EnvScanService.ScanToolsAsync"/></param>
    /// <param name="copyToClipboard">写剪贴板；默认用 <see cref="Clipboard.SetText(string)"/></param>
    public EnvScanViewModel(
        Func<Task<EnvScanService.HardwareInfo>>? scanHardware = null,
        Func<Task<List<EnvScanService.ToolResult>>>? scanTools = null,
        Action<string>? copyToClipboard = null)
    {
        _scanHardware = scanHardware ?? EnvScanService.ScanHardwareAsync;
        _scanTools = scanTools ?? EnvScanService.ScanToolsAsync;
        _copyToClipboard = copyToClipboard ?? Clipboard.SetText;
        _statusText = Lang.T("aienv.scanning");

        ScanCommand = new AsyncRelayCommand(ScanAsync);
        CopyReportCommand = new RelayCommand(CopyReport, () => _hardware is not null);
    }

    /// <summary>硬件摘要各行</summary>
    public ObservableCollection<EnvScanLine> HardwareLines { get; } = new();

    /// <summary>工具探测结果各行（按 agent / runtime / dep 分节）</summary>
    public ObservableCollection<EnvScanLine> ToolsLines { get; } = new();

    /// <summary>状态行文本（扫描中 / 汇总 / 失败）</summary>
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    /// <summary>是否正在扫描；驱动「重新扫描」按钮禁用态</summary>
    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (!SetProperty(ref _isScanning, value)) return;
            OnPropertyChanged(nameof(IsIdle));
        }
    }

    /// <summary>非扫描态（供绑定需要正向布尔值的场景）</summary>
    public bool IsIdle => !IsScanning;

    /// <summary>发起扫描（同时禁用自身直至完成）</summary>
    public ICommand ScanCommand { get; }

    /// <summary>复制纯文本报告（未扫描时不可用）</summary>
    public ICommand CopyReportCommand { get; }

    /// <summary>
    /// 执行一次体检：并发拉取硬件与工具，成功后重绘两个分区并更新状态行。
    /// 失败时状态行提示且保留旧数据（与原实现一致）。
    /// </summary>
    public async Task ScanAsync()
    {
        StatusText = Lang.T("aienv.scanning");
        IsScanning = true;
        try
        {
            var hwTask = _scanHardware();
            var toolsTask = _scanTools();
            _hardware = await hwTask;
            _tools = await toolsTask;
            RenderHardware(_hardware);
            RenderTools(_tools);
            StatusText = Lang.TF("aienv.summary", _tools.Count(t => t.Found), _tools.Count);
        }
        catch (Exception ex)
        {
            // 日志是诊断面，状态行是用户可见面
            RuntimeLog.Info("EnvScan", "scan failed: " + ex.Message);
            StatusText = Lang.T("aienv.scanFailed");
        }
        finally
        {
            IsScanning = false;
            CommandManager.InvalidateRequerySuggested(); // 扫描完成后刷新复制命令可用性
        }
    }

    /// <summary>硬件摘要：行格式与报告生成器共用同一组 i18n 键，保证窗口与复制文本一致。</summary>
    private void RenderHardware(EnvScanService.HardwareInfo hw)
    {
        HardwareLines.Clear();
        HardwareLines.Add(new EnvScanLine
        {
            Text = Lang.TF("aienv.report.cpu", hw.CpuName ?? Lang.T("common.unknown"),
                hw.CpuCores, hw.CpuThreads),
            IsEmphasized = true,
        });
        HardwareLines.Add(new EnvScanLine
        {
            Text = Lang.TF("aienv.report.mem", GB(hw.RamTotalBytes), GB(hw.RamAvailableBytes)),
        });
        HardwareLines.Add(new EnvScanLine
        {
            Text = Lang.TF("aienv.report.disk", GB(hw.SystemDiskFreeBytes)),
        });

        if (hw.Gpus.Count == 0)
        {
            HardwareLines.Add(new EnvScanLine { Text = Lang.T("aienv.report.gpuNone") });
        }

        foreach (var g in hw.Gpus)
        {
            var vram = g.VramBytes > 0 ? GB(g.VramBytes) : Lang.T("common.unknown");
            if (!g.VramExact && g.VramBytes > 0) vram = Lang.TF("aienv.report.estimate", vram);
            HardwareLines.Add(new EnvScanLine
            {
                Text = Lang.TF("aienv.report.gpu", g.Name, vram,
                    string.IsNullOrEmpty(g.DriverVersion) ? Lang.T("common.unknown") : g.DriverVersion!),
            });
        }
    }

    /// <summary>工具探测结果：按 agent / runtime / dep 三节分组，未探测到的行弱化显示</summary>
    private void RenderTools(List<EnvScanService.ToolResult> tools)
    {
        ToolsLines.Clear();
        string[] categories = { "agent", "runtime", "dep" };
        string[] sectionKeys = { "aienv.report.sectionAgent", "aienv.report.sectionRuntime", "aienv.report.sectionDep" };

        for (int i = 0; i < categories.Length; i++)
        {
            ToolsLines.Add(new EnvScanLine
            {
                Text = Lang.T(sectionKeys[i]),
                IsEmphasized = true,
                IsSectionStart = true,
            });

            foreach (var t in tools.Where(t => t.Category == categories[i]))
            {
                string text;
                if (t.GuiFragment != null)
                {
                    text = t.Found
                        ? Lang.TF("aienv.report.foundGui", t.Name, t.Version ?? "", t.GuiFragment)
                        : Lang.TF("aienv.report.missingGui", t.Name, t.GuiFragment);
                }
                else
                {
                    text = t.Found
                        ? Lang.TF("aienv.report.found", t.Name, t.Version ?? "")
                        : Lang.TF("aienv.report.missing", t.Name);
                }

                ToolsLines.Add(new EnvScanLine { Text = text.Trim(), IsMissing = !t.Found });
            }
        }
    }

    private void CopyReport()
    {
        if (_hardware is null) return;
        try
        {
            _copyToClipboard(EnvScanService.BuildReport(_hardware, _tools));
            StatusText = Lang.T("aienv.reportCopied");
        }
        catch (Exception ex)
        {
            // 剪贴板被占用等：不弹错误框，状态行保持（与原实现一致），仅记日志
            RuntimeLog.Warn("EnvScan", "复制报告失败: " + ex.Message);
        }
    }

    /// <summary>字节转 GB，保留 1 位小数；0 或负值显示 "0"</summary>
    private static string GB(long bytes) => bytes > 0 ? $"{bytes / 1024.0 / 1024 / 1024:F1} GB" : "0";
}
