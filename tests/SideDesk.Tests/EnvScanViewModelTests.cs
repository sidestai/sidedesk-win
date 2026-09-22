using System.Collections.Generic;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Services;
using SideDesk.ViewModels;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// EnvScanViewModel 单测（#72 Stage 2 试点）：UI 层首个 ViewModel 测试。
/// <para>
/// 扫描与剪贴板经构造参数注入替身，故**完全脱离 WPF 与真实硬件**。
/// 测试宿主无语言词典，<c>Lang.T</c> 回退返回键本身 —— 断言因此走结构与标志，
/// 不依赖具体译文（译文由 check-i18n 门禁保障）。
/// </para>
/// </summary>
public class EnvScanViewModelTests
{
    private static EnvScanService.HardwareInfo MakeHardware(
        List<EnvScanService.GpuInfo>? gpus = null, string? cpuName = "Test CPU")
        => new(cpuName, 8, 16,
            RamTotalBytes: 32L * 1024 * 1024 * 1024,
            RamAvailableBytes: 16L * 1024 * 1024 * 1024,
            Gpus: gpus ?? new List<EnvScanService.GpuInfo>(),
            OsVersion: "Windows Test",
            SystemDiskFreeBytes: 100L * 1024 * 1024 * 1024);

    private static EnvScanService.ToolResult MakeTool(
        string category, bool found, bool? gui = null, string id = "t1")
        => new(id, "Tool " + id, category, found,
            Version: found ? "1.0" : null, Path: found ? @"C:\t.exe" : null, GuiInstalled: gui);

    /// <summary>构造一个已完成扫描、可断言渲染结果的 VM</summary>
    private static async Task<EnvScanViewModel> ScannedAsync(
        EnvScanService.HardwareInfo hw, List<EnvScanService.ToolResult> tools,
        Action<string>? clipboard = null)
    {
        var vm = new EnvScanViewModel(
            () => Task.FromResult(hw),
            () => Task.FromResult(tools),
            clipboard ?? (_ => { }));
        await vm.ScanAsync();
        return vm;
    }

    // ===== 硬件区渲染 =====

    [Fact]
    public async Task 硬件区_仅CPU行强调其余不强调()
    {
        var gpus = new List<EnvScanService.GpuInfo> { new("GPU A", "1.0", 1024, VramExact: true) };

        var vm = await ScannedAsync(MakeHardware(gpus), new List<EnvScanService.ToolResult>());

        Assert.Equal(4, vm.HardwareLines.Count); // CPU + 内存 + 磁盘 + GPU
        Assert.True(vm.HardwareLines[0].IsEmphasized);  // CPU 行
        Assert.False(vm.HardwareLines[1].IsEmphasized); // 内存行
        Assert.False(vm.HardwareLines[2].IsEmphasized); // 磁盘行
    }

    [Fact]
    public async Task 硬件区_无GPU时输出未探测到行()
    {
        var vm = await ScannedAsync(MakeHardware(gpus: new List<EnvScanService.GpuInfo>()),
            new List<EnvScanService.ToolResult>());

        Assert.Equal(4, vm.HardwareLines.Count); // CPU + 内存 + 磁盘 + GPU缺失提示
    }

    [Fact]
    public async Task 硬件区_有GPU时逐个成行()
    {
        var gpus = new List<EnvScanService.GpuInfo>
        {
            new("GPU A", "1.0", 8L * 1024 * 1024 * 1024, VramExact: true),
            new("GPU B", null, 4L * 1024 * 1024 * 1024, VramExact: false),
        };

        var vm = await ScannedAsync(MakeHardware(gpus), new List<EnvScanService.ToolResult>());

        Assert.Equal(5, vm.HardwareLines.Count); // CPU + 内存 + 磁盘 + 2 GPU
    }

    // ===== 工具区渲染 =====

    [Fact]
    public async Task 工具区_按三类分节且每节标题为分节起点()
    {
        var tools = new List<EnvScanService.ToolResult>
        {
            MakeTool("agent", found: true, id: "a1"),
            MakeTool("runtime", found: true, id: "r1"),
            MakeTool("dep", found: true, id: "d1"),
        };

        var vm = await ScannedAsync(MakeHardware(), tools);

        // 3 个分节标题 + 3 条工具行
        Assert.Equal(6, vm.ToolsLines.Count);
        var headers = vm.ToolsLines.Where(l => l.IsSectionStart).ToList();
        Assert.Equal(3, headers.Count);
        Assert.All(headers, h => Assert.True(h.IsEmphasized));
    }

    [Fact]
    public async Task 工具区_未探测到的工具标记为缺失()
    {
        var tools = new List<EnvScanService.ToolResult>
        {
            MakeTool("agent", found: true, id: "ok"),
            MakeTool("agent", found: false, id: "missing"),
        };

        var vm = await ScannedAsync(MakeHardware(), tools);

        var toolLines = vm.ToolsLines.Where(l => !l.IsSectionStart).ToList();
        Assert.Equal(2, toolLines.Count);
        Assert.False(toolLines[0].IsMissing);
        Assert.True(toolLines[1].IsMissing);
    }

    [Fact]
    public async Task 工具区_无工具时仅有分节标题()
    {
        var vm = await ScannedAsync(MakeHardware(), new List<EnvScanService.ToolResult>());

        Assert.Equal(3, vm.ToolsLines.Count);
        Assert.All(vm.ToolsLines, l => Assert.True(l.IsSectionStart));
    }

    // ===== 状态行与扫描生命周期 =====

    [Fact]
    public async Task 扫描成功后状态行显示找到数汇总()
    {
        var tools = new List<EnvScanService.ToolResult>
        {
            MakeTool("agent", found: true, id: "a"),
            MakeTool("agent", found: false, id: "b"),
        };

        var vm = await ScannedAsync(MakeHardware(), tools);

        Assert.Equal(Lang.TF("aienv.summary", 1, 2), vm.StatusText);
    }

    [Fact]
    public async Task 扫描失败时状态行切换失败文案且不抛出()
    {
        var vm = new EnvScanViewModel(
            () => Task.FromException<EnvScanService.HardwareInfo>(new InvalidOperationException("boom")),
            () => Task.FromResult(new List<EnvScanService.ToolResult>()),
            _ => { });

        await vm.ScanAsync(); // 不应抛出

        Assert.Equal(Lang.T("aienv.scanFailed"), vm.StatusText);
        Assert.False(vm.IsScanning);
    }

    [Fact]
    public async Task 扫描期间IsScanning为真结束后为假()
    {
        var gate = new TaskCompletionSource<EnvScanService.HardwareInfo>();
        var vm = new EnvScanViewModel(
            () => gate.Task,
            () => Task.FromResult(new List<EnvScanService.ToolResult>()),
            _ => { });

        var scanning = vm.ScanAsync();
        Assert.True(vm.IsScanning);
        Assert.False(vm.IsIdle);

        gate.SetResult(MakeHardware());
        await scanning;

        Assert.False(vm.IsScanning);
        Assert.True(vm.IsIdle);
    }

    [Fact]
    public void 初始状态行为扫描中文案()
    {
        var vm = new EnvScanViewModel(() => Task.FromResult(MakeHardware()),
            () => Task.FromResult(new List<EnvScanService.ToolResult>()), _ => { });

        Assert.Equal(Lang.T("aienv.scanning"), vm.StatusText);
        Assert.Empty(vm.HardwareLines);
        Assert.Empty(vm.ToolsLines);
    }

    // ===== 复制报告 =====

    [Fact]
    public void 未扫描时复制命令不可用()
    {
        var vm = new EnvScanViewModel(() => Task.FromResult(MakeHardware()),
            () => Task.FromResult(new List<EnvScanService.ToolResult>()), _ => { });

        Assert.False(vm.CopyReportCommand.CanExecute(null));
    }

    [Fact]
    public async Task 扫描后复制命令写入报告文本()
    {
        string? copied = null;
        var hw = MakeHardware();
        var tools = new List<EnvScanService.ToolResult> { MakeTool("agent", found: true) };

        var vm = await ScannedAsync(hw, tools, s => copied = s);

        Assert.True(vm.CopyReportCommand.CanExecute(null));
        vm.CopyReportCommand.Execute(null);

        Assert.Equal(EnvScanService.BuildReport(hw, tools), copied);
        Assert.Equal(Lang.T("aienv.reportCopied"), vm.StatusText);
    }

    [Fact]
    public async Task 复制失败时不抛出且保留状态行()
    {
        var vm = await ScannedAsync(MakeHardware(), new List<EnvScanService.ToolResult>(),
            _ => throw new InvalidOperationException("剪贴板被占用"));

        var before = vm.StatusText;
        vm.CopyReportCommand.Execute(null); // 不应抛出

        Assert.Equal(before, vm.StatusText);
    }
}
