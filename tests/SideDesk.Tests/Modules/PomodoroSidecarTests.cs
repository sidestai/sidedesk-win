using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// PomodoroSidecar 进程契约测试（contracts/pomodoro/v1 / ADR-0018）。
/// 直接拉起**真模块 exe**（构建落位 src/SideDesk/bin/…/modules/PomodoroSidecar/），
/// 每个用例一个进程：阳性握手 + 各方法语义 + 阶段推进 + stdout 纪律验收钉子
/// （ADR-0018 §2：故意 Console.WriteLine 也不污染协议）。
/// </summary>
[Collection("PomodoroServiceSeam")]   // 进程级用例（真模块 exe），与 Sidecar 家族串行（#195 同因）
public class PomodoroSidecarTests
{
    private static string ExePath()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "SideDesk.slnx")))
            dir = Directory.GetParent(dir)?.FullName;
        var exe = Path.Combine(dir!, "src", "SideDesk", "bin", "Debug", "net10.0-windows10.0.19041",
            "modules", "PomodoroSidecar", "PomodoroSidecar.exe");
        Assert.True(File.Exists(exe), $"模块 exe 不存在（先构建解决方案）：{exe}");
        return exe;
    }

    // ---------- 进程包装 ----------

    private sealed class SidecarProc : IDisposable
    {
        public Process P { get; }
        public StreamWriter In { get; }
        public StreamReader Out { get; }

        public SidecarProc()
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
            P = Process.Start(psi) ?? throw new InvalidOperationException("进程启动失败");
            In = P.StandardInput;
            Out = P.StandardOutput;
        }

        public void Send(object frame) => In.WriteLine(JsonSerializer.Serialize(frame));

        public void SendRaw(string line) => In.WriteLine(line);

        /// <summary>读一帧 JSON；超时返回 null。非 JSON 行原样抛给调用方处理。</summary>
        public async Task<JsonElement?> ReadJsonAsync(int timeoutMs = 20000)
        {
            var t = Out.ReadLineAsync();
            var done = await Task.WhenAny(t, Task.Delay(timeoutMs));
            if (done != t) return null;
            var line = await t;
            if (line == null) return null;
            return JsonSerializer.Deserialize<JsonElement>(line);
        }

        /// <summary>循环读到谓词命中（跳过非 JSON 行 —— stdout 纪律测试的反向输入）。</summary>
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

    private static async Task<SidecarProc> StartHandshakenAsync()
    {
        var p = new SidecarProc();
        try
        {
            // 模块先发第一帧 initialize（ADR-0018 §3）
            var init = await p.ReadJsonAsync()
                ?? throw new TimeoutException("initialize 未到达");
            Assert.Equal("initialize", init.GetProperty("method").GetString());
            var ps = init.GetProperty("params");
            Assert.Equal("sidecar/v1", ps.GetProperty("protocolVersion").GetString());
            Assert.Equal("pomodoro", ps.GetProperty("moduleId").GetString());
            Assert.True(ps.TryGetProperty("capabilities", out _), "initialize 缺 capabilities 声明");
            Assert.True(ps.TryGetProperty("provides", out _), "initialize 缺 provides 声明");
            p.Send(new { jsonrpc = "2.0", id = "init-1", result = new { protocolVersion = "sidecar/v1" } });
            return p;
        }
        catch
        {
            p.Dispose();
            throw;
        }
    }

    /// <summary>取 State：方法回包的 result **就是** State（契约 methods schema 的 $ref），事件取 params.payload。</summary>
    private static JsonElement StateOf(JsonElement frame) =>
        frame.TryGetProperty("result", out var r) ? r
        : frame.GetProperty("params").GetProperty("payload");

    private static object Config(int completed = 0, string? date = null, bool autoStart = false) => new
    {
        workMinutes = 1,
        shortBreakMinutes = 1,
        longBreakMinutes = 1,
        longBreakInterval = 4,
        autoStartNext = autoStart,
        completedCount = completed,
        completedDate = date ?? DateTime.Now.ToString("yyyy-MM-dd"),
    };

    // ---------- 用例 ----------

    /// <summary>空闲退出（ADR-0018 §5 / 契约 config.set 的 idleExitSeconds）：
    /// 非运行态超过阈值 → 模块自退出且 exit code 0（宿主按干净退出分类，快照保留）。</summary>
    [Fact]
    public async Task 空闲超时_模块自退出且干净()
    {
        var p = await StartHandshakenAsync();
        // 手拼一帧（Config() 助手不带可选参数）：idleExitSeconds=1
        p.SendRaw("""{"jsonrpc":"2.0","id":"r1","method":"config.set","params":{"workMinutes":1,"shortBreakMinutes":1,"longBreakMinutes":1,"longBreakInterval":4,"autoStartNext":false,"completedCount":0,"completedDate":"2026-09-30","idleExitSeconds":1}}""");
        var reply = await p.ReadJsonAsync();
        Assert.True(reply!.Value.TryGetProperty("result", out _));

        // 不启动计时器 → 1s 空闲 → 自退出（宽限到 10s）
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!p.P.HasExited && DateTime.UtcNow < deadline)
            await Task.Delay(200);
        Assert.True(p.P.HasExited, "模块未在空闲阈值后自退出");
        Assert.Equal(0, p.P.ExitCode);
    }

    [Fact]
    public async Task 运行中_不触发空闲退出()
    {
        var p = await StartHandshakenAsync();
        p.Send(new { jsonrpc = "2.0", id = "r1", method = "config.set", @params = Config() });
        await p.ReadJsonAsync();
        p.Send(new { jsonrpc = "2.0", id = "r2", method = "timer.arm",
                    @params = new { mode = "Work", remainingSeconds = 60, run = true } });
        await p.ReadJsonAsync();

        // 运行中持续有 tick 流量，且运行态永不空闲退出——3.5s 后必须仍存活
        await Task.Delay(3500);
        Assert.False(p.P.HasExited, "运行中的模块不应触发空闲退出");
    }

    [Fact]
    public async Task ConfigSet重放现场_返回完整State()
    {
        using var p = await StartHandshakenAsync();
        p.Send(new { jsonrpc = "2.0", id = "r1", method = "config.set", @params = Config(completed: 2) });
        var reply = await p.ReadJsonAsync();
        var st = StateOf(reply!.Value);
        Assert.Equal("Work", st.GetProperty("mode").GetString());
        Assert.Equal(2, st.GetProperty("completedCount").GetInt32());
        Assert.Equal(60, st.GetProperty("totalSeconds").GetDouble());
        Assert.Equal(60, st.GetProperty("remainingSeconds").GetDouble());
        Assert.False(st.GetProperty("isRunning").GetBoolean());
    }

    [Fact]
    public async Task Arm启动暂停_墙钟结算()
    {
        using var p = await StartHandshakenAsync();
        p.Send(new { jsonrpc = "2.0", id = "r1", method = "config.set", @params = Config() });
        await p.ReadJsonAsync();
        p.Send(new { jsonrpc = "2.0", id = "r2", method = "timer.arm",
                    @params = new { mode = "Work", remainingSeconds = 3, run = false } });
        var armed = await p.ReadJsonAsync();
        Assert.Equal(3, StateOf(armed!.Value).GetProperty("remainingSeconds").GetDouble());

        p.Send(new { jsonrpc = "2.0", id = "r3", method = "timer.start" });
        var started = await p.ReadJsonAsync();
        Assert.True(StateOf(started!.Value).GetProperty("isRunning").GetBoolean());

        await Task.Delay(1300);   // 至少吃到一个 tick 事件
        p.Send(new { jsonrpc = "2.0", id = "r4", method = "timer.pause" });
        var paused = await p.ReadUntilAsync(
            f => f.TryGetProperty("id", out var i) && i.GetString() == "r4");
        var st = StateOf(paused);
        Assert.False(st.GetProperty("isRunning").GetBoolean());
        Assert.InRange(st.GetProperty("remainingSeconds").GetDouble(), 0, 2.5);   // 比满值少 —— 墙钟在走
    }

    [Fact]
    public async Task 阶段结束_计数切短休息_无自动开始()
    {
        using var p = await StartHandshakenAsync();
        p.Send(new { jsonrpc = "2.0", id = "r1", method = "config.set", @params = Config(completed: 2) });
        await p.ReadJsonAsync();
        p.Send(new { jsonrpc = "2.0", id = "r2", method = "timer.arm",
                    @params = new { mode = "Work", remainingSeconds = 1, run = true } });

        var end = await p.ReadUntilAsync(
            f => f.TryGetProperty("params", out var pp) && pp.TryGetProperty("payload", out var pl)
                 && pl.TryGetProperty("phaseEnded", out var pe) && pe.GetBoolean());
        var st = end.GetProperty("params").GetProperty("payload");
        Assert.Equal("Work", st.GetProperty("endedMode").GetString());
        Assert.Equal("ShortBreak", st.GetProperty("mode").GetString());
        Assert.Equal(3, st.GetProperty("completedCount").GetInt32());
        Assert.False(st.GetProperty("isRunning").GetBoolean());
    }

    [Fact]
    public async Task 长休息间隔_逢N进长休()
    {
        using var p = await StartHandshakenAsync();
        p.Send(new { jsonrpc = "2.0", id = "r1", method = "config.set", @params = Config(completed: 3) });
        await p.ReadJsonAsync();
        p.Send(new { jsonrpc = "2.0", id = "r2", method = "timer.arm",
                    @params = new { mode = "Work", remainingSeconds = 1, run = true } });

        var end = await p.ReadUntilAsync(
            f => f.TryGetProperty("params", out var pp) && pp.TryGetProperty("payload", out var pl)
                 && pl.TryGetProperty("phaseEnded", out var pe) && pe.GetBoolean());
        Assert.Equal("LongBreak", end.GetProperty("params").GetProperty("payload").GetProperty("mode").GetString());
    }

    [Fact]
    public async Task 自动开始下一阶段()
    {
        using var p = await StartHandshakenAsync();
        p.Send(new { jsonrpc = "2.0", id = "r1", method = "config.set", @params = Config(completed: 1, autoStart: true) });
        await p.ReadJsonAsync();
        p.Send(new { jsonrpc = "2.0", id = "r2", method = "timer.arm",
                    @params = new { mode = "Work", remainingSeconds = 1, run = true } });

        var next = await p.ReadUntilAsync(f =>
        {
            if (!f.TryGetProperty("params", out var pp) || !pp.TryGetProperty("payload", out var pl)) return false;
            return pl.TryGetProperty("mode", out var m) && m.GetString() == "ShortBreak"
                   && pl.TryGetProperty("isRunning", out var r) && r.GetBoolean();
        });
        Assert.True(next.GetProperty("params").GetProperty("payload")
            .GetProperty("remainingSeconds").GetDouble() > 0);
    }

    [Fact]
    public async Task 跨天清零_完成后计数归一()
    {
        using var p = await StartHandshakenAsync();
        p.Send(new { jsonrpc = "2.0", id = "r1", method = "config.set",
                    @params = Config(completed: 5, date: "2000-01-01") });
        await p.ReadJsonAsync();
        p.Send(new { jsonrpc = "2.0", id = "r2", method = "timer.arm",
                    @params = new { mode = "Work", remainingSeconds = 1, run = true } });

        var end = await p.ReadUntilAsync(
            f => f.TryGetProperty("params", out var pp) && pp.TryGetProperty("payload", out var pl)
                 && pl.TryGetProperty("phaseEnded", out var pe) && pe.GetBoolean());
        var st = end.GetProperty("params").GetProperty("payload");
        Assert.Equal(1, st.GetProperty("completedCount").GetInt32());   // 旧日期 → 清零后再 +1
        Assert.Equal(DateTime.Now.ToString("yyyy-MM-dd"), st.GetProperty("completedDate").GetString());
    }

    /// <summary>ADR-0018 §2 验收钉子：模块故意往 Console.Out 打非 JSON 行，协议必须仍然可用。</summary>
    [Fact]
    public async Task stdout纪律_故意污染不破坏协议()
    {
        using var p = await StartHandshakenAsync();
        p.Send(new { jsonrpc = "2.0", id = "r1", method = "config.set", @params = Config() });
        await p.ReadJsonAsync();

        p.Send(new { jsonrpc = "2.0", id = "r2", method = "test.noise" });
        var reply = await p.ReadUntilAsync(
            f => f.TryGetProperty("id", out var i) && i.GetString() == "r2");   // 噪声行被跳过
        Assert.True(reply.GetProperty("result").GetProperty("ok").GetBoolean());

        // 协议仍然活着：后续方法照常应答
        p.Send(new { jsonrpc = "2.0", id = "r3", method = "timer.start" });
        var started = await p.ReadJsonAsync();
        Assert.True(StateOf(started!.Value).GetProperty("isRunning").GetBoolean());
    }

    [Fact]
    public async Task 未知方法回32601_非法模式回领域1001()
    {
        using var p = await StartHandshakenAsync();

        p.Send(new { jsonrpc = "2.0", id = "u1", method = "nope.nothing" });
        var unk = await p.ReadUntilAsync(
            f => f.TryGetProperty("id", out var i) && i.GetString() == "u1");
        Assert.Equal(-32601, unk.GetProperty("error").GetProperty("code").GetInt32());

        p.Send(new { jsonrpc = "2.0", id = "u2", method = "mode.set", @params = new { mode = "Nope" } });
        var bad = await p.ReadUntilAsync(
            f => f.TryGetProperty("id", out var i) && i.GetString() == "u2");
        var err = bad.GetProperty("error");
        Assert.Equal(1001, err.GetProperty("code").GetInt32());
        Assert.Equal("invalid_mode", err.GetProperty("data").GetProperty("kind").GetString());
        Assert.Equal("@pomodoro.errorInvalidMode", err.GetProperty("data").GetProperty("userMessage").GetString());
    }

    [Fact]
    public async Task 非法配置回1002()
    {
        using var p = await StartHandshakenAsync();
        p.Send(new { jsonrpc = "2.0", id = "r1", method = "config.set",
                    @params = new { workMinutes = 0, shortBreakMinutes = 5, longBreakMinutes = 15,
                                    longBreakInterval = 4, autoStartNext = false,
                                    completedCount = 0, completedDate = "2026-09-29" } });
        var bad = await p.ReadUntilAsync(
            f => f.TryGetProperty("id", out var i) && i.GetString() == "r1");
        Assert.Equal(1002, bad.GetProperty("error").GetProperty("code").GetInt32());
    }
}
