using System;
using System.IO;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// API Bus 进程级 E2E（#162）：假模块（usebus 模式）声明 log.*/test.* →
/// 调宿主 log.write（应成功）+ store.get（未声明 → 2001 拒），结果经 event 转证回宿主断言。
/// </summary>
[Trait("Category", "Integration")]
[Collection("PomodoroServiceSeam")]
public class ModuleApiBusE2ETests
{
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
    public async Task Bus调用_授权通过_未声明被拒_经事件转证()
    {
        using var host = CreateHost();
        var proofs = new ConcurrentQueue<(string Step, string Key, bool Flag)>();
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
        while (proofs.Count < 2 && DateTime.UtcNow < deadline)
            await Task.Delay(200);

        Assert.True(proofs.Count >= 2, "未在时限内收到两条 bus-proof 事件");
        var list = proofs.ToArray();
        Assert.True(list.Any(p => p is { Item1: "log", Item3: true }),
            "log.write 应成功；实际: " + string.Join(" || ", list.Select(p => $"{p.Item1} flag={p.Item3} raw={p.Item2}"))
            + "；wire: [" + string.Join(" | ", wire) + "]");
        Assert.Contains(list, p => p is { Item1: "store", Item3: true });        // store.get 被宿主拒（2001）
    }
}
