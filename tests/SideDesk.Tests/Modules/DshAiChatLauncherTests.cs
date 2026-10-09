using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// DshAiChatLauncher（AI 助手按钮 DSH 接管分流器，#494）测试：模式分流边界、
/// 未装提示（仅模块明确回答 not_installed）、边车失败不误报。
/// 经 PowerShell 假模块 + DSH_SIDECAR_INJECT 注入态驱动（与 DshModuleServiceTests 同款基建）。
/// </summary>
[Collection("PomodoroServiceSeam")]
public class DshAiChatLauncherTests : IDisposable
{
    private readonly string _authDir;
    private readonly string _injectBackup;
    private readonly List<(string Msg, string? Title)> _prompts = new();

    private static string FakeModulePath =>
        Path.Combine(AppContext.BaseDirectory, "fixtures", "FakeDshModule.ps1");

    public DshAiChatLauncherTests()
    {
        _authDir = Path.Combine(Path.GetTempPath(), "dsh-launcher-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_authDir);
        ModuleAuthorizationStore.DirOverride = _authDir;
        _injectBackup = Environment.GetEnvironmentVariable("DSH_SIDECAR_INJECT") ?? "";
        DshAiChatLauncher.PromptSeam = (msg, title) => _prompts.Add((msg, title));
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("DSH_SIDECAR_INJECT", _injectBackup.Length == 0 ? null : _injectBackup);
        ModuleAuthorizationStore.DirOverride = null;
        DshAiChatLauncher.ResetForTest();
        try { Directory.Delete(_authDir, true); } catch { }
    }

    /// <summary>把服务的 spawn 接缝指到 PowerShell 假模块（同 DshModuleServiceTests）。</summary>
    private static void PointAtFakeModule()
    {
        var ps = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        DshModuleService.ExePathProvider = () => File.Exists(ps) ? ps : "powershell.exe";
        DshModuleService.ArgsProvider = () =>
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{FakeModulePath}\" -Mode ok";
    }

    private static void ResetSeams()
    {
        DshModuleService.ExePathProvider = () => DshModuleService.ExePath;
        DshModuleService.ArgsProvider = static () => "";
    }

    [Theory]
    [InlineData(null)]
    [InlineData("web")]
    [InlineData("client")]
    [InlineData("auto")]
    [InlineData("Dsh")]
    public void 非dsh模式_不接管也不提示(string? mode)
    {
        try
        {
            Assert.False(DshAiChatLauncher.TryTakeOver(mode));
            Assert.Empty(_prompts);
            Assert.Null(DshAiChatLauncher.LastFlightForTest);   // 未拉起后台任务
        }
        finally { ResetSeams(); }
    }

    [Fact]
    public async Task dsh模式_模块答未安装_提示用户()
    {
        Environment.SetEnvironmentVariable("DSH_SIDECAR_INJECT",
            """{"state":"not_installed","detail":"注入"}""");
        PointAtFakeModule();
        try
        {
            Assert.True(DshAiChatLauncher.TryTakeOver("dsh"));
            await (DshAiChatLauncher.LastFlightForTest ?? Task.CompletedTask);

            var prompt = Assert.Single(_prompts);
            Assert.Equal(SideDesk.Framework.Lang.T("dsh.notInstalled"), prompt.Msg);
            Assert.Equal(SideDesk.Framework.Lang.T("common.notice"), prompt.Title);
        }
        finally { ResetSeams(); }
    }

    [Fact]
    public async Task dsh模式_模块答运行中_不提示()
    {
        Environment.SetEnvironmentVariable("DSH_SIDECAR_INJECT",
            """{"state":"running","exePath":"C:/x/dsh.cmd","detail":"注入"}""");
        PointAtFakeModule();
        try
        {
            Assert.True(DshAiChatLauncher.TryTakeOver("dsh"));
            await (DshAiChatLauncher.LastFlightForTest ?? Task.CompletedTask);

            Assert.Empty(_prompts);   // 已装：深链已发，无需任何提示
        }
        finally { ResetSeams(); }
    }

    [Fact]
    public async Task dsh模式_边车起不来_不误报未安装()
    {
        // 产物缺失 → EnsureStartedAsync 快速失败 → OpenWithStateAsync 回 null（状态未知）
        DshModuleService.ExePathProvider = () => Path.Combine(Path.GetTempPath(), "no-such", "DshSidecar.exe");
        try
        {
            Assert.True(DshAiChatLauncher.TryTakeOver("dsh"));
            await (DshAiChatLauncher.LastFlightForTest ?? Task.CompletedTask);

            Assert.Empty(_prompts);   // 快照默认态虽是 not_installed，但边车失败不得误报
        }
        finally { ResetSeams(); }
    }
}
