using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.ViewModels;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// ToolsSettingsViewModel 单测（[UI-2] #72 Stage 4d 第九批）：设置-工具页迁 MVVM 后的行为契约。
/// <para>
/// 整改前这些控件的事件处理器散在 <c>SettingsWindow.xaml.cs</c> 的「工具 - 任务栏标题锁定」region
/// （该 region 还混着通用页 / 快捷键页 / 左侧面板的处理器）与 <c>SettingsWindow.Diagnostics.cs</c> 分片里，
/// 初值写在跨全页的 <c>LoadCurrentSettings()</c> 中，零测试覆盖。
/// 现在宿主能力经 <see cref="IToolsSettingsSeam"/> 注入替身（开关落盘 + 服务启停 + 状态查询 + 诊断导出），
/// 完全脱离 WPF、磁盘与服务。测试宿主无语言词典，<c>Lang.T/TF</c> 回退返回键本身。
/// </para>
/// </summary>
public class ToolsSettingsViewModelTests
{
    /// <summary>工具页宿主替身：内存开关 + 调用记录 + 可注入异常</summary>
    private sealed class SpySeam : IToolsSettingsSeam
    {
        public bool TitleLock { get; set; }

        public bool Mcp { get; set; }

        public bool Http { get; set; }

        public int Port { get; set; } = 19195;

        public bool Usage { get; set; }

        public bool AutoStart { get; set; }

        public (bool Enabled, bool Running, int Port) Status { get; set; }

        public (string Level, bool KeyboardLog, bool HttpLog) Diag { get; set; } = ("Info", false, true);

        public string EffectiveLevel { get; set; } = "Info";

        public string ExportPath { get; set; } = @"C:\logs\bundle.zip";

        public Exception? ExportThrows { get; set; }

        public Exception? OpenFolderThrows { get; set; }

        public List<string> Calls { get; } = new();

        public List<string> AppliedLevels { get; } = new();

        public List<bool> KeyboardLogWrites { get; } = new();

        public List<bool> HttpLogWrites { get; } = new();

        public bool TitleLockEnabled
        {
            get => TitleLock;
            set { Calls.Add("titleLock:" + value); TitleLock = value; }
        }

        public bool McpServerEnabled
        {
            get => Mcp;
            set { Calls.Add("mcp:" + value); Mcp = value; }
        }

        public bool HttpServerEnabled
        {
            get => Http;
            set { Calls.Add("http:" + value); Http = value; }
        }

        public int HttpServerPort
        {
            get => Port;
            set { Calls.Add("port:" + value); Port = value; }
        }

        public bool UsageStatsEnabled
        {
            get => Usage;
            set { Calls.Add("usage:" + value); Usage = value; }
        }

        public bool AutoStartEnabled
        {
            get => AutoStart;
            set { Calls.Add("autoStart:" + value); AutoStart = value; }
        }

        public (bool Enabled, bool Running, int Port) HttpServerStatus => Status;

        public (string Level, bool KeyboardLog, bool HttpLog) Diagnostics => Diag;

        public string ApplyLogLevel(string level)
        {
            AppliedLevels.Add(level);
            return EffectiveLevel;
        }

        public void SetKeyboardLog(bool enabled) => KeyboardLogWrites.Add(enabled);

        public void SetHttpLog(bool enabled) => HttpLogWrites.Add(enabled);

        public void OpenLogFolder()
        {
            Calls.Add("openLogFolder");
            if (OpenFolderThrows != null) throw OpenFolderThrows;
        }

        public string ExportBundle()
        {
            Calls.Add("export");
            if (ExportThrows != null) throw ExportThrows;
            return ExportPath;
        }
    }

    private static ToolsSettingsViewModel Build(SpySeam seam, out List<int> pickerCalls)
    {
        var calls = new List<int>();
        pickerCalls = calls;
        var vm = new ToolsSettingsViewModel(seam);
        vm.OpenTitleLockPicker = () => calls.Add(1);
        return vm;
    }

    [Fact]
    public void 构造时_读入设置与服务状态()
    {
        var seam = new SpySeam
        {
            TitleLock = true,
            Mcp = true,
            Http = true,
            Port = 8080,
            Usage = true,
            AutoStart = true,
            Status = (true, true, 8080),
            Diag = ("Warn", true, false),
        };

        var vm = new ToolsSettingsViewModel(seam);

        Assert.True(vm.TitleLockEnabled);
        Assert.True(vm.McpServerEnabled);
        Assert.True(vm.HttpServerEnabled);
        Assert.Equal("8080", vm.HttpPortText);
        Assert.True(vm.UsageStatsEnabled);
        Assert.True(vm.AutoStartEnabled);
        Assert.Equal("Warn", vm.LogLevel);
        Assert.True(vm.KeyboardLogEnabled);
        Assert.False(vm.HttpLogEnabled);
        Assert.Equal(Lang.TF("settings.httpServerRunning", 8080), vm.HttpStatusText);

        // 加载过程不应触发任何落盘（等价于整改前的 _isLoading 抑制）
        Assert.Empty(seam.Calls);
        Assert.Empty(seam.AppliedLevels);
        Assert.Empty(seam.KeyboardLogWrites);
        Assert.Empty(seam.HttpLogWrites);
    }

    [Fact]
    public void 状态行_未启用显示已停止_启用未运行显示未运行()
    {
        var seam = new SpySeam { Status = (false, false, 0) };
        var vm = new ToolsSettingsViewModel(seam);
        Assert.Equal(Lang.T("common.stopped"), vm.HttpStatusText);

        seam.Status = (true, false, 19195);
        vm.RefreshHttpStatus();
        Assert.Equal(Lang.T("settings.httpServerNotRunning"), vm.HttpStatusText);
    }

    [Fact]
    public void 五个开关_逐个落盘()
    {
        var seam = new SpySeam();
        var vm = new ToolsSettingsViewModel(seam);

        vm.TitleLockEnabled = true;
        vm.McpServerEnabled = true;
        vm.HttpServerEnabled = true;
        vm.UsageStatsEnabled = true;
        vm.AutoStartEnabled = true;

        Assert.Equal(
            new[] { "titleLock:True", "mcp:True", "http:True", "usage:True", "autoStart:True" },
            seam.Calls);
    }

    [Fact]
    public void 切换HTTP开关_状态行随之刷新()
    {
        var seam = new SpySeam { Status = (false, false, 0) };
        var vm = new ToolsSettingsViewModel(seam);

        seam.Status = (true, true, 19195);      // 服务启动后
        vm.HttpServerEnabled = true;

        Assert.Contains("http:True", seam.Calls);
        Assert.Equal(Lang.TF("settings.httpServerRunning", 19195), vm.HttpStatusText);
    }

    [Fact]
    public void 端口_合法值落盘并回显()
    {
        var seam = new SpySeam { Port = 19195, Status = (true, true, 19195) };
        var vm = new ToolsSettingsViewModel(seam);

        vm.HttpPortText = " 25000 ";
        vm.ApplyHttpPortCommand.Execute(null);

        Assert.Contains("port:25000", seam.Calls);
        Assert.Equal("25000", vm.HttpPortText);
        Assert.Equal(Lang.TF("settings.httpServerRunning", 19195), vm.HttpStatusText);
    }

    [Fact]
    public void 端口_非法值回退为当前设置值()
    {
        var seam = new SpySeam { Port = 19195 };
        var vm = new ToolsSettingsViewModel(seam);

        vm.HttpPortText = "70000";
        vm.ApplyHttpPort();
        Assert.Equal("19195", vm.HttpPortText);
        Assert.DoesNotContain(seam.Calls, c => c.StartsWith("port:"));

        vm.HttpPortText = "abc";
        vm.ApplyHttpPort();
        Assert.Equal("19195", vm.HttpPortText);
    }

    [Fact]
    public void 日志级别_切换落盘并提示实际生效级别()
    {
        var seam = new SpySeam { EffectiveLevel = "Info" };   // 环境变量优先时以环境变量为准
        var vm = new ToolsSettingsViewModel(seam);

        vm.LogLevel = "Warn";

        Assert.Equal(new[] { "Warn" }, seam.AppliedLevels);
        Assert.Equal(Lang.TF("settings.diagnosticsLogLevelApplied", "Info"), vm.DiagnosticsStatusText);
    }

    [Fact]
    public void 日志级别_未知值回落Info()
    {
        var seam = new SpySeam { Diag = ("Verbose", false, true) };
        var vm = new ToolsSettingsViewModel(seam);

        Assert.Equal("Info", vm.LogLevel);
        Assert.Empty(seam.AppliedLevels);        // 加载不落盘
    }

    [Fact]
    public void 键盘日志_写设置()
    {
        var seam = new SpySeam();
        var vm = new ToolsSettingsViewModel(seam);

        vm.KeyboardLogEnabled = true;

        Assert.Equal(new[] { true }, seam.KeyboardLogWrites);
    }

    [Fact]
    public async Task 导出诊断_成功写入路径()
    {
        var seam = new SpySeam();
        var vm = new ToolsSettingsViewModel(seam);

        await vm.ExportDiagnosticsAsync();

        Assert.Equal(Lang.TF("settings.diagnosticsExported", seam.ExportPath), vm.DiagnosticsStatusText);
    }

    [Fact]
    public async Task 导出诊断_失败写入原因()
    {
        var seam = new SpySeam { ExportThrows = new InvalidOperationException("磁盘已满") };
        var vm = new ToolsSettingsViewModel(seam);

        await vm.ExportDiagnosticsAsync();

        Assert.Equal(Lang.TF("settings.diagnosticsExportFailed", "磁盘已满"), vm.DiagnosticsStatusText);
    }

    [Fact]
    public void 打开日志目录_异常写入状态行()
    {
        var seam = new SpySeam { OpenFolderThrows = new InvalidOperationException("拒绝访问") };
        var vm = new ToolsSettingsViewModel(seam);

        vm.OpenLogFolderCommand.Execute(null);

        Assert.Contains("openLogFolder", seam.Calls);
        Assert.Equal(Lang.TF("settings.diagnosticsExportFailed", "拒绝访问"), vm.DiagnosticsStatusText);
    }

    [Fact]
    public void 标题锁定_命令转发到注入的钩子()
    {
        var seam = new SpySeam();
        var vm = Build(seam, out var pickerCalls);

        vm.OpenTitleLockPickerCommand.Execute(null);

        Assert.Single(pickerCalls);
    }

    [Fact]
    public void 再次进页面_按最新设置与服务状态重读()
    {
        var seam = new SpySeam { TitleLock = true, Status = (true, true, 19195) };
        var vm = new ToolsSettingsViewModel(seam);
        seam.TitleLock = false;
        seam.Status = (false, false, 19195);

        vm.OnPageShown();

        Assert.False(vm.TitleLockEnabled);
        Assert.Equal(Lang.T("common.stopped"), vm.HttpStatusText);
        Assert.Empty(seam.Calls);
    }

    // ---------- 第三方模块区（#708；独立段 VM，接缝单独替身） ----------

    private sealed class ModuleToolsSpySeam : SideDesk.ViewModels.IModuleToolsSeam
    {
        public List<SideDesk.ViewModels.ModuleToolRowViewModel> Rows { get; set; } = new();

        public IReadOnlyList<SideDesk.ViewModels.ModuleToolRowViewModel> ScanMountable() => Rows;
    }

    [Fact]
    public void 第三方模块区_只列声明了工具或悬浮形态的模块()
    {
        // 过源在接缝实现（ModuleToolsSeam.ScanMountable）：形态判定/目录扫描在那边，
        // 段 VM 只管装配与可见性——这里钉住接缝契约（非 tool/overlay 不进列表）
        var seam = new ModuleToolsSpySeam();
        var section = new SideDesk.ViewModels.ModuleToolsSectionViewModel(seam);
        Assert.Empty(section.Rows);                        // 无模块：空且整区隐藏
        Assert.False(section.HasAny);

        seam.Rows = new List<SideDesk.ViewModels.ModuleToolRowViewModel>
        {
            new(new SideDesk.Models.ModuleManifest { Id = "tool-and-overlay", Mounts = new List<string> { "tool", "overlay", "card" } }),
        };

        section.Load();

        var row = Assert.Single(section.Rows);
        Assert.Equal("tool-and-overlay", row.Manifest.Id);
        Assert.True(row.HasTool);
        Assert.True(row.HasOverlay);
        Assert.True(section.HasAny);
    }

    [Fact]
    public void 第三方模块区_开窗命令回调页面钩子并回传清单()
    {
        var seam = new ModuleToolsSpySeam
        {
            Rows = new List<SideDesk.ViewModels.ModuleToolRowViewModel>
            {
                new(new SideDesk.Models.ModuleManifest { Id = "t", Mounts = new List<string> { "tool" } }),
            },
        };
        var section = new SideDesk.ViewModels.ModuleToolsSectionViewModel(seam);
        SideDesk.Models.ModuleManifest? opened = null;
        section.OpenModuleTool = m => opened = m;

        section.OpenToolCommand.Execute(section.Rows[0]);

        Assert.NotNull(opened);
        Assert.Equal("t", opened!.Id);
    }
}
