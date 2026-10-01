using System;
using System.IO;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// API Bus 进程级 E2E（#162）：假模块（usebus 模式）声明 log.*/test.*/http.* →
/// 调宿主 log.write（应成功）+ store.get（未声明 → 2001 拒）+ http.fetch 打环回
/// （SSRF 卫兵 → 2003 拒，ADR-0023），结果经 event 转证回宿主断言。
///
/// <para>跑在单测工程**不带 Integration 标记**——与 ModuleSidecarHostTests 同款
/// （拉 PowerShell 夹具秒级）。曾因误标 Integration 落在两个 CI 作业的过滤缝里
/// （单测排它、集成作业只在另一工程跑），#171 授权闸上线后它红过而无人看见——已修。</para>
/// </summary>
[Collection("PomodoroServiceSeam")]
public class ModuleApiBusE2ETests : IDisposable
{
    private readonly string _authDir =
        Path.Combine(Path.GetTempPath(), "sd-bus-e2e-" + Guid.NewGuid().ToString("N"));

    public ModuleApiBusE2ETests()
    {
        // 授权种子（#171 授权闸）：假模块须被授予，否则 Bus 恒拒（fail-closed）
        Directory.CreateDirectory(_authDir);
        ModuleAuthorizationStore.DirOverride = _authDir;
        ModuleAuthorizationStore.Set("fake-module",
            ModuleAuthorizationStore.ModuleGrant.Granted,
            new[] { "log.*", "test.*", "http.*" });
    }

    public void Dispose() => ModuleAuthorizationStore.DirOverride = null;

    private static ModuleSidecarHost CreateHost()
    {
        var ps = "powershell.exe";
        var fixture = Path.Combine(AppContext.BaseDirectory, "fixtures", "FakeModule.ps1");
        var host = new ModuleSidecarHost(ps,
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{fixture}\" -Mode usebus");
        host.ApiBus = ModuleApiBus.Default;
        return host;
    }

    [Fact]
    public async Task Bus调用_授权通过_未声明被拒_SSRF被拒_经事件转证()
    {
        using var host = CreateHost();
        var proofs = new ConcurrentQueue<(string Step, string Raw, bool Flag)>();
        var wire = new ConcurrentQueue<string>();
        host.EventReceived += (topic, payload) =>
        {
            if (topic == "wire")
            {
                var line = payload is { } wp && wp.TryGetProperty("line", out var l) ? l.GetString() : "(null)";
                wire.Enqueue(line ?? "(空)");
                return;
            }
            if (topic != "bus-proof" || payload is not { } pl) return;
            var step = pl.TryGetProperty("step", out var s) ? s.GetString() ?? "" : "";
            var flag = (pl.TryGetProperty("ok", out var ok) && ok.ValueKind == System.Text.Json.JsonValueKind.True)
                       || (pl.TryGetProperty("rejected", out var rj) && rj.ValueKind == System.Text.Json.JsonValueKind.True);
            var raw = pl.TryGetProperty("raw", out var rw) ? rw.GetString() : "(无)";
            proofs.Enqueue((step, raw ?? "", flag));
        };

        await host.StartAsync(handshakeTimeoutMs: 15000);

        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (proofs.Count < 3 && DateTime.UtcNow < deadline)
            await Task.Delay(200);

        var list = proofs.ToArray();
        var diag = "实际: " + string.Join(" || ", list.Select(p => $"{p.Step} flag={p.Flag} raw={p.Raw}"))
                 + "；wire: [" + string.Join(" | ", wire) + "]";
        Assert.True(list.Any(p => p is { Step: "log", Flag: true }), "log.write 应成功；" + diag);
        Assert.Contains(list, p => p is { Step: "store", Flag: true });   // store.get 被宿主拒（2001）
        Assert.Contains(list, p => p is { Step: "ssrf", Flag: true });    // http.fetch 打环回被 SSRF 卫兵拒（2003）
    }
}
