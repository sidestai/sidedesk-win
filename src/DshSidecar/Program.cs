using System.Text;
using System.Text.Json;
using DshSidecar;

namespace DshSidecar;

/// <summary>
/// DSH 模块 Sidecar 入口（ADR-0018）：stdio 上的 NDJSON / JSON-RPC 2.0。
///
/// <para><b>stdout 纪律（ADR-0018 §2）</b>：启动即把 <see cref="Console.Out"/> 重定向到
/// stderr —— 任何库的非 JSON 输出都污染不了协议；协议写入器持有
/// <see cref="Console.OpenStandardOutput"/> 的原始流。</para>
///
/// <para><b>握手（ADR-0018 §3）</b>：模块先发第一帧 initialize（协议版本/模块 id/能力声明），
/// 宿主校验后回 result；回 error 或断流即退出（宿主会回收进程并按 HandshakeRejected 显形）。</para>
///
/// <para>与番茄钟不同，本模块无周期帧（DSH 状态无秒级语义）：每次方法落点后立即发一帧
/// state 事件，其余时间静默等 stdin。无空闲退出计时器——撤退由宿主 OnPanelVisibility 驱动
/// （contracts/dsh/v1/README.md 所有权表）。</para>
/// </summary>
internal static class Program
{
    public const string ProtocolVersion = SideDesk.Contracts.DshContract.ProtocolVersion;
    public const string ModuleId = SideDesk.Contracts.DshContract.ModuleId;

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
                capabilities = SideDesk.Contracts.DshContract.Capabilities,
                provides = SideDesk.Contracts.DshContract.Provides,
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

        var locator = new DshLocator();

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
                var root = doc.RootElement;
                var idEl = root.TryGetProperty("id", out var i) ? i : (JsonElement?)default;
                var id = idEl?.ValueKind == JsonValueKind.String ? idEl.Value.GetString() ?? "" : "";
                var method = root.TryGetProperty("method", out var m) ? m.GetString() : null;

                DshOutcome? outcome = null;
                DshDomainException? domain = null;
                try
                {
                    outcome = method switch
                    {
                        SideDesk.Contracts.DshContract.Methods.DshScan => locator.Scan(),
                        SideDesk.Contracts.DshContract.Methods.DshOpen => locator.Open(),
                        _ => null,
                    };
                }
                catch (DshDomainException ex) { domain = ex; }

                if (method == null)
                {
                    SendFrame(new { jsonrpc = "2.0", id, error = new { code = -32600, message = "invalid request" } });
                }
                else if (outcome == null && domain == null)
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
                            data = new { kind = domain.Kind, retryable = true, userMessage = domain.UserMessage },
                        },
                    });
                }
                else
                {
                    SendFrame(new { jsonrpc = "2.0", id, result = outcome!.ToMethodResult() });
                    // 每次落点后立即一帧 state 事件（契约 events.schema）
                    SendFrame(new
                    {
                        jsonrpc = "2.0",
                        method = "event",
                        @params = new { topic = SideDesk.Contracts.DshContract.EventTopics.State, payload = outcome.ToEventPayload() },
                    });
                }
            }
        }

        return 0;   // 宿主正常关闭（stdin EOF）
    }
}
