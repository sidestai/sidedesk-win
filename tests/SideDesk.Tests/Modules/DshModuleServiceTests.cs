using System;
using System.IO;
using System.Threading.Tasks;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// DshModuleService 宿主运行器测试（#176）：exe/args 经接缝指向 PowerShell 假模块
/// （fixtures/FakeDshModule.ps1，零额外构建产物）。握手/授权种子/能力违约/握手超时。
/// </summary>
/// <remarks>挂在 PomodoroServiceSeam 集合：本类翻转 ModuleSidecarHost/ModuleAuthorizationStore
/// 的全局接缝（ExePathProvider/ArgsProvider/DirOverride），与同接缝的既有一并串行。</remarks>
[Collection("PomodoroServiceSeam")]
public class DshModuleServiceTests : IDisposable
{
    private readonly string _authDir;
    private readonly string _injectBackup;

    private static string FakeModulePath =>
        Path.Combine(AppContext.BaseDirectory, "fixtures", "FakeDshModule.ps1");

    public DshModuleServiceTests()
    {
        _authDir = Path.Combine(Path.GetTempPath(), "dsh-modsvc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_authDir);
        ModuleAuthorizationStore.DirOverride = _authDir;
        _injectBackup = Environment.GetEnvironmentVariable("DSH_SIDECAR_INJECT") ?? "";
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("DSH_SIDECAR_INJECT", _injectBackup.Length == 0 ? null : _injectBackup);
        ModuleAuthorizationStore.DirOverride = null;
        try { Directory.Delete(_authDir, true); } catch { }
    }

    /// <summary>把服务的 spawn 接缝指到 PowerShell 假模块（mode 见夹具）。
    /// 用全路径——EnsureStartedAsync 先做 File.Exists 产物检查，裸 "powershell.exe" 会被拒。</summary>
    private static void PointAtFakeModule(string mode)
    {
        var ps = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        DshModuleService.ExePathProvider = () => File.Exists(ps) ? ps : "powershell.exe";
        DshModuleService.ArgsProvider = () =>
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{FakeModulePath}\" -Mode {mode}";
    }

    private static void ResetSeams()
    {
        DshModuleService.ExePathProvider = () => DshModuleService.ExePath;
        DshModuleService.ArgsProvider = static () => "";
    }

    [Fact]
    public async Task 假模块握手_注入态ready且快照落点()
    {
        Environment.SetEnvironmentVariable("DSH_SIDECAR_INJECT", """{"state":"running","exePath":"C:/x/dsh.cmd","detail":"注入"}""");
        PointAtFakeModule("ok");
        var svc = new DshModuleService();
        try
        {
            var changed = 0;
            svc.MirrorChanged += () => changed++;
            await svc.EnsureStartedAsync();
            // scan 回包与 state 事件帧背靠背上线——事件分发是异步泵，轮询等落点（不赌顺序）
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (svc.Snapshot.State != "running" && DateTime.UtcNow < deadline)
                await Task.Delay(100);
            Assert.True(svc.Snapshot.Ready);
            Assert.Equal("running", svc.Snapshot.State);
            Assert.Equal("注入", svc.Snapshot.Detail);
            Assert.True(changed > 0, "MirrorChanged 应已触发");

            // 授权种子（#163）：官方模块 EnsureSeeded 已落，且幂等（重复种子不炸不覆盖）
            Assert.Equal(ModuleAuthorizationStore.ModuleGrant.Granted,
                ModuleAuthorizationStore.Get("dsh")!.Status);
            ModuleAuthorizationStore.EnsureSeeded("dsh", Array.Empty<string>());
            Assert.Equal(ModuleAuthorizationStore.ModuleGrant.Granted,
                ModuleAuthorizationStore.Get("dsh")!.Status);
        }
        finally
        {
            svc.Dispose();
            ResetSeams();
        }
    }

    [Fact]
    public async Task 能力违约_握手被拒且不可恢复()
    {
        PointAtFakeModule("badcaps");
        var svc = new DshModuleService();
        try
        {
            var ex = await Assert.ThrowsAsync<ModuleSidecarException>(() => svc.EnsureStartedAsync());
            Assert.Equal(SidecarFailureKind.HandshakeRejected, ex.Kind);
            Assert.False(ex.Recoverable);
            Assert.False(svc.Snapshot.Ready);
            Assert.NotNull(svc.Snapshot.Failure);
        }
        finally
        {
            svc.Dispose();
            ResetSeams();
        }
    }

    [Fact]
    public async Task 握手超时_显形HandshakeTimeout()
    {
        PointAtFakeModule("silent");
        var svc = new DshModuleService();
        try
        {
            var ex = await Assert.ThrowsAsync<ModuleSidecarException>(
                () => svc.EnsureStartedAsync(handshakeTimeoutMs: 2000));
            Assert.Equal(SidecarFailureKind.HandshakeTimeout, ex.Kind);
        }
        finally
        {
            svc.Dispose();
            ResetSeams();
        }
    }

    [Fact]
    public async Task OpenWithState_注入态回传落点状态()
    {
        Environment.SetEnvironmentVariable("DSH_SIDECAR_INJECT",
            """{"state":"not_installed","detail":"注入"}""");
        PointAtFakeModule("ok");
        var svc = new DshModuleService();
        try
        {
            var state = await svc.OpenWithStateAsync();
            Assert.Equal("not_installed", state);   // dsh.open 的 result 投影（#494 按钮按此提示）
        }
        finally
        {
            svc.Dispose();
            ResetSeams();
        }
    }

    [Fact]
    public async Task OpenWithState_边车失败回null而非误报未安装()
    {
        DshModuleService.ExePathProvider = () => Path.Combine(Path.GetTempPath(), "no-such", "DshSidecar.exe");
        var svc = new DshModuleService();
        try
        {
            var state = await svc.OpenWithStateAsync();
            Assert.Null(state);   // 状态未知≠未安装（快照默认态是 not_installed，不能直接读它）
            Assert.False(svc.Snapshot.Ready);
            Assert.NotNull(svc.Snapshot.Failure);
        }
        finally
        {
            svc.Dispose();
            ResetSeams();
        }
    }
}
