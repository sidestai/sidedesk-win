using System.Text;
using System.Text.Json;
using PomodoroSidecar;

namespace PomodoroSidecar;

/// <summary>
/// 模块 Sidecar 入口（ADR-0018）：stdio 上的 NDJSON / JSON-RPC 2.0。
///
/// <para><b>stdout 纪律（ADR-0018 §2）</b>：启动即把 <see cref="Console.Out"/> 重定向到
/// stderr —— 任何库的非 JSON 输出都污染不了协议；协议写入器持有
/// <see cref="Console.OpenStandardOutput"/> 的原始流。验收钉子是
/// <c>test.noise</c> 方法（故意 <c>Console.WriteLine</c>，宿主侧断言协议无损）。</para>
///
/// <para><b>握手（ADR-0018 §3）</b>：模块先发第一帧 initialize（协议版本/模块 id/能力声明），
/// 宿主校验后回 result；回 error 或断流即退出（宿主会回收进程并按 HandshakeRejected 显形）。</para>
/// </summary>
internal static class Program
{
    public const string ProtocolVersion = SideDesk.Contracts.PomodoroContract.ProtocolVersion;
    public const string ModuleId = SideDesk.Contracts.PomodoroContract.ModuleId;

    private static int Main()
    {
        // 协议写入器先持有原始 stdout，再把 Console.Out 掉包成 stderr（顺序不能反）
        using var protocol = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        Console.SetOut(Console.Error);

        var stdin = Console.In;
        var writeLock = new object();
        void SendFrame(object frame)
        {
            lock (writeLock)
                protocol.WriteLine(JsonSerializer.Serialize(frame));
        }

        // ---- 握手：模块先发 initialize ----
        SendFrame(new
        {
            jsonrpc = "2.0",
            id = "init-1",
            method = "initialize",
            @params = new
            {
                protocolVersion = ProtocolVersion,
                moduleId = ModuleId,
                capabilities = SideDesk.Contracts.PomodoroContract.Capabilities,
                provides = SideDesk.Contracts.PomodoroContract.Provides,
            },
        });

        var replyLine = stdin.ReadLine();
        if (replyLine == null) return 2;                       // 宿主拒绝后直接杀进程 → EOF
        try
        {
            using var reply = JsonDocument.Parse(replyLine);
            if (reply.RootElement.TryGetProperty("error", out _)) return 3;   // 被拒（版本/形状不符）
        }
        catch
        {
            return 4;   // 宿主回包不是 JSON —— 环境不对，速死（stderr 里有诊断）
        }

        // ---- 引擎与事件出口 ----
        void EmitState(JsonElement state) => SendFrame(new
        {
            jsonrpc = "2.0",
            method = "event",
            @params = new { topic = SideDesk.Contracts.PomodoroContract.EventTopics.State, payload = state },
        });
        using var engine = new PomodoroEngine(EmitState);

        // ---- 请求循环 ----
        string? line;
        while ((line = stdin.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            JsonDocument doc;
            try { doc = JsonDocument.Parse(line); }
            catch
            {
                // 宿主→模块方向不该出现非 JSON 行；回 parse error 并继续（stderr 已有诊断）
                SendFrame(new { jsonrpc = "2.0", id = "", error = new { code = -32700, message = "parse error" } });
                continue;
            }
            using (doc)
            {
                engine.Touch();   // 任意 stdin 流量刷新空闲窗口（ADR-0018 §5 空闲退出）
                var root = doc.RootElement;
                var idEl = root.TryGetProperty("id", out var i) ? i : (JsonElement?)default;
                var id = idEl?.ValueKind == JsonValueKind.String ? idEl.Value.GetString() ?? "" : "";
                var method = root.TryGetProperty("method", out var m) ? m.GetString() : null;

                object? result = null;
                SidecarDomainException? domain = null;
                try
                {
                    result = method switch
                    {
                        SideDesk.Contracts.PomodoroContract.Methods.ConfigSet => engine.ApplyConfig(root.GetProperty("params")),
                        SideDesk.Contracts.PomodoroContract.Methods.TimerArm => engine.Arm(root.GetProperty("params")),
                        SideDesk.Contracts.PomodoroContract.Methods.TimerStart => engine.Start(),
                        SideDesk.Contracts.PomodoroContract.Methods.TimerPause => engine.Pause(),
                        SideDesk.Contracts.PomodoroContract.Methods.TimerReset => engine.Reset(),
                        SideDesk.Contracts.PomodoroContract.Methods.ModeSet => engine.SetMode(root.GetProperty("params")),
                        // ADR-0018 §2 验收钉子：故意污染 stdout，随后协议必须仍然可用
                        SideDesk.Contracts.PomodoroContract.Methods.TestNoise => Noise(),
                        _ => null,
                    };
                }
                catch (SidecarDomainException ex) { domain = ex; }
                catch (KeyNotFoundException)
                {
                    domain = new SidecarDomainException(1002, "invalid_config", "@pomodoro.errorInvalidConfig");
                }

                if (method == null)
                {
                    SendFrame(new { jsonrpc = "2.0", id, error = new { code = -32600, message = "invalid request" } });
                }
                else if (result == null && domain == null && method != "test.noise")
                {
                    // 未知方法：JSON-RPC 保留段 -32601 —— 让宿主侧立刻显形，不是静默
                    SendFrame(new { jsonrpc = "2.0", id, error = new { code = -32601, message = $"method not found: {method}" } });
                }
                else if (domain != null)
                {
                    SendFrame(new
                    {
                        jsonrpc = "2.0",
                        id,
                        error = new
                        {
                            code = domain.Code,
                            message = domain.Kind,
                            data = new { kind = domain.Kind, retryable = false, userMessage = domain.UserMessage },
                        },
                    });
                }
                else
                {
                    SendFrame(new { jsonrpc = "2.0", id, result });
                }
            }
        }

        return 0;   // 宿主正常关闭（stdin EOF）

        static object Noise()
        {
            Console.WriteLine("this line is deliberately not json (ADR-0018 s2 probe)");
            return new { ok = true };
        }
    }
}
