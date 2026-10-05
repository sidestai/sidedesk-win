using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// DshSidecar 进程契约测试（contracts/dsh/v1 / ADR-0018，#176）。
/// 直接拉起**真模块 exe**（构建落位 src/SideDesk/bin/…/modules/DshSidecar/），
/// 每个用例一个进程：阳性握手 + scan/open 三态（DSH_SIDECAR_INJECT 注入，CI 无真 DSH）
/// + 事件帧形状 + 未知方法 -32601。
/// </summary>
[Collection("PomodoroServiceSeam")]   // 进程级用例（真模块 exe），与 Sidecar 家族串行（#195 同因）
public class DshSidecarTests
{
    private static string ExePath()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "SideDesk.slnx")))
            dir = Directory.GetParent(dir)?.FullName;
        var exe = Path.Combine(dir!, "src", "SideDesk", "bin", "Debug", "net10.0-windows10.0.19041",
            "modules", "DshSidecar", "DshSidecar.exe");
        Assert.True(File.Exists(exe), $"模块 exe 不存在（先构建解决方案）：{exe}");
        return exe;
    }

    // ---------- 进程包装 ----------

    private sealed class SidecarProc : IDisposable
    {
        public Process P { get; }
        public StreamWriter In { get; }
        public StreamReader Out { get; }

        public SidecarProc(string? injectJson = null)
        {
            var exe = ExePath();
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = Path.GetDirectoryName(exe)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            if (injectJson != null) psi.EnvironmentVariables["DSH_SIDECAR_INJECT"] = injectJson;
            P = Process.Start(psi) ?? throw new InvalidOperationException("进程启动失败");
            In = P.StandardInput;
            Out = P.StandardOutput;
        }

        public void Send(object frame) => In.WriteLine(JsonSerializer.Serialize(frame));

        public async Task<JsonElement?> ReadJsonAsync(int timeoutMs = 20000)
        {
            var t = Out.ReadLineAsync();
            var done = await Task.WhenAny(t, Task.Delay(timeoutMs));
            if (done != t) return null;
            var line = await t;
            if (line == null) return null;
            return JsonSerializer.Deserialize<JsonElement>(line);
        }

        public async Task<JsonElement> ReadUntilAsync(Func<JsonElement, bool> pred, int timeoutMs = 20000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                var frame = await ReadJsonAsync((int)(deadline - DateTime.UtcNow).TotalMilliseconds);
                if (frame == null) break;
                if (pred(frame.Value)) return frame.Value;
            }
            throw new TimeoutException("等待目标帧超时");
        }

        public void Dispose()
        {
            try { In.Dispose(); } catch { }
            try { if (!P.HasExited) P.Kill(entireProcessTree: true); } catch { }
            try { P.Dispose(); } catch { }
        }
    }

    private static async Task<SidecarProc> StartHandshakenAsync(string? injectJson = null)
    {
        var p = new SidecarProc(injectJson);
        try
        {
            // 模块先发第一帧 initialize（ADR-0018 §3）
            var init = await p.ReadJsonAsync()
                ?? throw new TimeoutException("initialize 未到达");
            Assert.Equal("initialize", init.GetProperty("method").GetString());
            var ps = init.GetProperty("params");
            Assert.Equal("sidecar/v1", ps.GetProperty("protocolVersion").GetString());
            Assert.Equal("dsh", ps.GetProperty("moduleId").GetString());
            Assert.Equal("dsh.state", ps.GetProperty("provides")[0].GetString());
            p.Send(new { jsonrpc = "2.0", id = "init-1", result = new { protocolVersion = "sidecar/v1" } });
            return p;
        }
        catch
        {
            p.Dispose();
            throw;
        }
    }

    private static JsonElement StateOf(JsonElement frame) =>
        frame.TryGetProperty("result", out var r) ? r
        : frame.GetProperty("params").GetProperty("payload");

    // ---------- 用例 ----------

    [Fact]
    public async Task 握手_模块先发_常量来自契约()
    {
        using var p = await StartHandshakenAsync();
        // 握手后立即可用：scan 有应答即协议循环活着
        p.Send(new { jsonrpc = "2.0", id = "r1", method = "dsh.scan" });
        var reply = await p.ReadUntilAsync(f => f.TryGetProperty("id", out var i) && i.GetString() == "r1");
        Assert.True(reply.TryGetProperty("result", out _));
    }

    [Fact]
    public async Task Scan注入态_三态全携带()
    {
        foreach (var state in new[] { "not_installed", "stopped", "running" })
        {
            var inject = """{"state":"STATE","exePath":"C:/x/dsh.cmd","detail":"注入"}""".Replace("STATE", state);
            using var p = await StartHandshakenAsync(inject);
            p.Send(new { jsonrpc = "2.0", id = "r1", method = "dsh.scan" });
            var reply = await p.ReadUntilAsync(f => f.TryGetProperty("id", out var i) && i.GetString() == "r1");
            var st = StateOf(reply);
            Assert.Equal(state, st.GetProperty("state").GetString());
            Assert.Equal("C:/x/dsh.cmd", st.GetProperty("exePath").GetString());
        }
    }

    [Fact]
    public async Task Scan后跟State事件帧()
    {
        using var p = await StartHandshakenAsync("""{"state":"running","detail":"注入"}""");
        p.Send(new { jsonrpc = "2.0", id = "r1", method = "dsh.scan" });
        var ev = await p.ReadUntilAsync(f =>
        {
            if (!f.TryGetProperty("params", out var pp)) return false;
            return pp.TryGetProperty("topic", out var t) && t.GetString() == "state";
        });
        var payload = ev.GetProperty("params").GetProperty("payload");
        Assert.Equal("running", payload.GetProperty("state").GetString());
        Assert.Equal("注入", payload.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Open注入态_不真启动只回State()
    {
        // 注入态 open 不得触发任何真实激活（CI 无 DSH；真激活语义由真机验收承担）
        using var p = await StartHandshakenAsync("""{"state":"stopped","detail":"injected"}""");
        p.Send(new { jsonrpc = "2.0", id = "r1", method = "dsh.open" });
        var reply = await p.ReadUntilAsync(f => f.TryGetProperty("id", out var i) && i.GetString() == "r1");
        Assert.Equal("stopped", StateOf(reply).GetProperty("state").GetString());
        Assert.True(p.P.HasExited == false, "open 后进程应仍在服务");
    }

    [Fact]
    public async Task 未知方法回32601()
    {
        using var p = await StartHandshakenAsync();
        p.Send(new { jsonrpc = "2.0", id = "u1", method = "nope.nothing" });
        var unk = await p.ReadUntilAsync(f => f.TryGetProperty("id", out var i) && i.GetString() == "u1");
        Assert.Equal(-32601, unk.GetProperty("error").GetProperty("code").GetInt32());
    }
}
