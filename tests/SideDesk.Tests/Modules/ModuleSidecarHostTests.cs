using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 模块 Sidecar 宿主契约测试（ADR-0018 §6 三条硬规则 / ADR-0021 **G6 权威道**）。
/// 假模块是 fixtures/FakeModule.ps1（PowerShell，零额外构建产物），每个 Mode 只违反/遵守
/// 一条规则 —— 阳性对照（ok）与各失败形态一一对应。
/// 子进程较慢（PowerShell 冷启动），超时一律放宽到 15s。
/// </summary>
[Collection("PomodoroServiceSeam")]   // 进程级用例与 Bus/E2E 家族串行（#195）：并行时 PowerShell 冷启动 + 杀软扫描会顶穿 15s 握手线
public class ModuleSidecarHostTests
{
    private static string FakeModulePath =>
        Path.Combine(AppContext.BaseDirectory, "fixtures", "FakeModule.ps1");

    private static ModuleSidecarHost CreateHost(string mode) =>
        new("powershell.exe",
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{FakeModulePath}\" -Mode {mode}");

    [Fact]
    public void 契约生成物与宿主协议常量_跨侧一致()
    {
        // 生成物（contracts 源）与泛型宿主的协议版本必须逐字相等——漂移在此显形。
        // 方法名/错误码的字面量钉子由进程级用例承担（线级阳性）。
        Assert.Equal("sidecar/v1", SideDesk.Contracts.PomodoroContract.ProtocolVersion);
        Assert.Equal("pomodoro", SideDesk.Contracts.PomodoroContract.ModuleId);
        Assert.Equal(ModuleSidecarHost.ProtocolVersion, SideDesk.Contracts.PomodoroContract.ProtocolVersion);
        Assert.Equal("config.set", SideDesk.Contracts.PomodoroContract.Methods.ConfigSet);
        Assert.Equal(1002, SideDesk.Contracts.PomodoroContract.Errors.InvalidConfig);
    }

    [Fact]
    public async Task 阳性_握手成功进Ready_调用拿到result()
    {
        using var host = CreateHost("ok");
        await host.StartAsync(handshakeTimeoutMs: 15000);

        Assert.Equal(ModuleRuntimeState.Ready, host.State);
        Assert.Equal("fake-module", host.ModuleId);

        var reply = await host.InvokeAsync("ping", new { n = 1 }, timeoutMs: 15000);
        Assert.False(reply.IsError);
        Assert.NotNull(reply.Result);
        Assert.True(reply.Result!.Value.TryGetProperty("pong", out var pong) && pong.GetBoolean());

        // StartAsync 二次调用 = 协议破坏（确定性）
        await Assert.ThrowsAsync<ModuleSidecarException>(() => host.StartAsync(handshakeTimeoutMs: 15000));
    }

    [Fact]
    public async Task 协议版本不符_握手被拒且不可恢复()
    {
        using var host = CreateHost("badversion");
        var ex = await Assert.ThrowsAsync<ModuleSidecarException>(
            () => host.StartAsync(handshakeTimeoutMs: 15000));
        Assert.Equal(SidecarFailureKind.HandshakeRejected, ex.Kind);
        Assert.False(ex.Recoverable);   // 版本不匹配重启一万次也是同一结果
    }

    [Fact]
    public async Task 缺moduleId_握手被拒()
    {
        using var host = CreateHost("nomoduleid");
        var ex = await Assert.ThrowsAsync<ModuleSidecarException>(
            () => host.StartAsync(handshakeTimeoutMs: 15000));
        Assert.Equal(SidecarFailureKind.HandshakeRejected, ex.Kind);
        Assert.False(ex.Recoverable);
    }

    [Fact]
    public async Task 模块活着但沉默_握手按超时显形()
    {
        using var host = CreateHost("silent");
        var ex = await Assert.ThrowsAsync<ModuleSidecarException>(
            () => host.StartAsync(handshakeTimeoutMs: 2500));
        Assert.Equal(SidecarFailureKind.HandshakeTimeout, ex.Kind);
        Assert.True(ex.Recoverable);   // 冷启动慢可能就好
    }

    /// <summary>G6 的核心断言（ADR-0021 表）：向故意半路死亡的假模块发请求 →
    /// 收到边界失败（Exited），**绝不是空结果**。</summary>
    [Fact]
    public async Task G6_调用半路死亡的模块_收到Exited边界失败_绝不是空结果()
    {
        using var host = CreateHost("die-on-invoke");
        await host.StartAsync(handshakeTimeoutMs: 15000);

        var ex = await Assert.ThrowsAsync<ModuleSidecarException>(
            () => host.InvokeAsync("work", null, timeoutMs: 15000));
        Assert.Equal(SidecarFailureKind.Exited, ex.Kind);
        Assert.True(ex.Recoverable);
        Assert.Contains("about to die", ex.StderrTail);   // 崩溃取证：stderr 尾随随异常交给调用方
    }

    [Fact]
    public async Task 业务失败与边界失败分流_模块error保真上抛()
    {
        using var host = CreateHost("bizerror");
        await host.StartAsync(handshakeTimeoutMs: 15000);

        // 业务失败是**返回值**不是异常（轴一右侧）—— data 三约定原样可达
        var reply = await host.InvokeAsync("work", null, timeoutMs: 15000);
        Assert.True(reply.IsError);
        Assert.Equal(1500, reply.ErrorCode);
        Assert.Equal("domain failure sample", reply.ErrorMessage);
        Assert.NotNull(reply.ErrorData);
        Assert.Equal("domain_error", reply.ErrorData!.Value.GetProperty("kind").GetString());
        Assert.Equal("@fake/error", reply.ErrorData!.Value.GetProperty("userMessage").GetString());
    }

    [Fact]
    public async Task stdout污染被检出但不中断协议()
    {
        using var host = CreateHost("garbage");
        await host.StartAsync(handshakeTimeoutMs: 15000);   // 第一帧前有一行污染

        var reply = await host.InvokeAsync("ping", null, timeoutMs: 15000);   // 调用途中再一行污染 + 正常应答
        Assert.False(reply.IsError);
        Assert.True(reply.Result!.Value.TryGetProperty("pong", out var pong) && pong.GetBoolean());
    }

    [Fact]
    public async Task 握手期进程死亡按Exited显形且带stderr尾随()
    {
        using var host = CreateHost("stderr-exit");
        var ex = await Assert.ThrowsAsync<ModuleSidecarException>(
            () => host.StartAsync(handshakeTimeoutMs: 20000));
        Assert.Equal(SidecarFailureKind.Exited, ex.Kind);   // 不是 HandshakeTimeout —— 死因要如实
        Assert.True(ex.Recoverable);
        Assert.Contains("diag-line-2", ex.StderrTail);
    }

    /// <summary>接管声明（ADR-0019 §3 / #214）：initialize 的 supersedes 必须原样透传到校验钩子，
    /// 且宿主自己也要持有它（UI/审计要能读到「这个模块想接管什么」）。</summary>
    [Fact]
    public async Task 接管声明_握手透传到校验钩子与宿主属性()
    {
        using var host = CreateHost("supersede");
        IReadOnlyList<string>? seenProvided = null, seenSupersedes = null;
        host.CapabilityValidator = (_, provided, supersedes) =>
        {
            seenProvided = provided;
            seenSupersedes = supersedes;
        };

        await host.StartAsync(handshakeTimeoutMs: 15000);

        Assert.Equal(ModuleRuntimeState.Ready, host.State);
        Assert.Contains("pomodoro.state", seenProvided!);
        Assert.Equal(new[] { "pomodoro.state" }, seenSupersedes!);
        Assert.Equal(new[] { "pomodoro.state" }, host.DeclaredSupersedes);
    }

    /// <summary>未确认的接管必须在校验钩子处显形为 HandshakeRejected（不重试）——
    /// 这是「接管需用户确认」的真正落点：不是 UI 提示，而是握手失败。</summary>
    [Fact]
    public async Task 接管未确认_握手按被拒显形()
    {
        using var host = CreateHost("supersede");
        host.CapabilityValidator = (declared, provided, supersedes) =>
        {
            var errors = CapabilityRegistry.Validate("fake-module", declared, provided, supersedes,
                (_, _) => false);   // 用户尚未确认
            if (errors.Count > 0)
                throw new ModuleSidecarException(SidecarFailureKind.HandshakeRejected,
                    string.Join("; ", errors), recoverable: false, string.Join("\n", host.StderrTailLines()));
        };

        var ex = await Assert.ThrowsAsync<ModuleSidecarException>(
            () => host.StartAsync(handshakeTimeoutMs: 15000));
        Assert.Equal(SidecarFailureKind.HandshakeRejected, ex.Kind);
        Assert.False(ex.Recoverable);
        Assert.Contains("capability_supersede_pending", ex.Message);
    }

    /// <summary>
    /// **释放即真的退出**（#772 的回归钉子）：`Dispose` 返回后，模块目录必须已经能删。
    ///
    /// <para>缺陷形态：`KillProc` 只发 `Kill` 不等退出，`Dispose` 立刻返回，调用方紧接着
    /// `Directory.Delete` 就撞 `The process cannot access the file ... being used by another
    /// process`。生产侧同一路径是设置页「卸载模块」按钮；测试侧是 `VcodeModuleUiChainTests`
    /// 的收尾断言（实测 8 跑 7 红）。</para>
    ///
    /// <para><b>为什么这条能稳定复现</b>：它把「删目录」放在 `Dispose` 之后**紧接着**做，
    /// 中间不给操作系统任何喘息——正是缺陷的最小形态。修复前必红，修复后必绿。</para>
    /// </summary>
    [Fact]
    public async Task 释放即退出_Dispose后模块目录可立即删除()
    {
        // 造一个一次性模块目录：假模块脚本与它的 cwd 都在里面，删除时同样受占用影响
        var dir = Path.Combine(Path.GetTempPath(), "sidecar-release-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // 边车进程的「入口文件」= 一份脚本副本，进程会锁住它（与真模块锁 vcode.exe 同形）
            var entry = Path.Combine(dir, "FakeModule.ps1");
            File.Copy(FakeModulePath, entry);

            var host = new ModuleSidecarHost("powershell.exe",
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{entry}\" -Mode ok");
            await host.StartAsync(handshakeTimeoutMs: 15000);
            Assert.Equal(ModuleRuntimeState.Ready, host.State);

            host.Dispose();

            // 关键断言：不给任何缓冲，立刻删
            Directory.Delete(dir, recursive: true);
            Assert.False(Directory.Exists(dir));
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
            catch (IOException) { /* 静默: 清理失败不影响用例判定（临时目录由系统兜底） */ }
        }
    }
}
