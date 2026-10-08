using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SideDesk.Services.Modules;

/// <summary>
/// 一次模块调用的回复：业务失败（<see cref="IsError"/>，码段语义见 ADR-0018 §6）与
/// 成功 result 严格分流 —— 调用方永远拿到明确形态，没有"看起来像成功"的第三种。
/// </summary>
public sealed class ModuleReply
{
    public bool IsError { get; init; }
    public System.Text.Json.JsonElement? Result { get; init; }
    public int ErrorCode { get; init; }
    public string ErrorMessage { get; init; } = "";
    public System.Text.Json.JsonElement? ErrorData { get; init; }
}

/// <summary>
/// 模块 Sidecar 宿主（ADR-0018 第一批）：一个长驻子进程 + stdio 上的 NDJSON/JSON-RPC 2.0。
///
/// <para><b>三条硬规则的落实处</b>（ADR-0018 §6）：</para>
/// <list type="number">
/// <item>每个 <see cref="InvokeAsync"/> 恰好产出一个终态：result / error / 宿主合成的
/// <see cref="ModuleSidecarException"/> —— pending 表的每一项最终必然被完成。</item>
/// <item>宿主维护 pending 表；进程死亡时**所有** pending 以 <see cref="SidecarFailureKind.Exited"/>
/// 完成 —— "走到终点却没有终态帧"是被检出的状态，不是成功。这条是对
/// AgentGatewayClient.DispatchAsync「流关闭即返回成功」那类缺陷的机制化免疫。</item>
/// <item>空结果与无结果不混同：调用方拿到的是 result 或异常，没有第三种"看起来像成功"的形态。</item>
/// </list>
///
/// <para><b>生命周期</b>：NotStarted → Starting(握手) → Ready → Exited。spawn 用
/// <c>SidecarReaper.Attach</c>（kill-on-close 作业）—— 宿主崩溃/被杀时内核连带回收。</para>
///
/// <para><b>stderr 纪律</b>（ADR-0018 §1）：stderr 专供诊断；宿主保留末尾若干行，崩溃时经
/// <see cref="ModuleSidecarException.StderrTail"/> 交给调用方/日志。</para>
/// </summary>
public sealed partial class ModuleSidecarHost : IModuleRuntime
{
    /// <summary>协议版本闸（ADR-0018 §3）：不认识即拒绝，不静默降级。</summary>
    public const string ProtocolVersion = "sidecar/v1";

    /// <summary>stderr 保留的行数（崩溃取证用）。</summary>
    private const int StderrTailCapacity = 16;

    private readonly ProcessStartInfo _startInfo;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<ModuleReply>> _pending = new();
    private readonly ConcurrentQueue<string> _stderrTail = new();
    private readonly SidecarReaperProxy _reaper = new();

    private Process? _proc;
    private StreamWriter? _stdin;
    private int _idSeq;
    private int _state = (int)ModuleRuntimeState.NotStarted;
    private string _moduleId = "";
    private bool _disposed;

    /// <summary>当前状态（线程安全）。</summary>
    public ModuleRuntimeState State => (ModuleRuntimeState)Volatile.Read(ref _state);

    /// <summary>信任层：经本宿主运行的模块都是可信模块（ADR-0019 §6）。</summary>
    public ModuleTrustTier Tier => ModuleTrustTier.Trusted;

    /// <summary>边界失败的统一投影（ADR-0027）。触发点 = **调用点之外的失败**：进程退出、启动/握手失败
    /// —— 这些没有调用方在等异常，观察者（池的审计、降级态看板）只能靠事件知道。
    /// 调用期的失败由 <see cref="InvokeAsync"/> 直接抛给调用方，不重复广播。</summary>
    public event Action<ModuleRuntimeFault>? Faulted;

    /// <summary>握手成功的模块 id（initialize 的 params.moduleId）。</summary>
    public string ModuleId => _moduleId;

    /// <summary>进程退出（崩溃/正常）。宿主在此把所有 pending 以 Exited 完成（硬规则 2）。</summary>
    public event Action<int>? Exited;

    /// <summary>
    /// 模块上行事件（ADR-0018 §1：通知帧 <c>event(topic,payload)</c>，无 id）。
    /// **后台线程触发**；payload 缺 topic 键时为 null。订阅者抛异常只记日志，不炸泵。
    /// 事件是否触发受 <see cref="SubscribeTopic"/>/<see cref="UnsubscribeTopic"/> 控制。
    /// </summary>
    public event Action<string, System.Text.Json.JsonElement?>? EventReceived;

    /// <summary>
    /// 模块命令声明（ADR-0031 P2）：通知帧 <c>commands.declare</c>（无 id，params.commands 数组）。
    /// **后台线程触发**（帧泵）；订阅方（ModuleCommandRouter）负责登记命令总线。
    /// 整集语义：每次声明替换该模块的全部命令（与 CommandBus.Declare 同口径）。
    /// </summary>
    public event Action<IReadOnlyList<ModuleCommandDecl>>? CommandsDeclared;

    /// <summary>已订阅的 topic（空集 = 全量透传）。调用 <see cref="SubscribeTopic"/>/<see cref="UnsubscribeTopic"/> 变更。</summary>
    private readonly HashSet<string> _subscribedTopics = new(StringComparer.Ordinal);

    /// <summary>订阅一个 topic（仅已订阅的 topic 会触发 <see cref="EventReceived"/>；空集 = 全量）。</summary>
    public void SubscribeTopic(string topic)
    {
        lock (_subscribedTopics) _subscribedTopics.Add(topic);
    }

    /// <summary>退订一个 topic。</summary>
    public void UnsubscribeTopic(string topic)
    {
        lock (_subscribedTopics) _subscribedTopics.Remove(topic);
    }

    /// <summary>topic 是否已订阅（空集 = 全量透传）。</summary>
    private bool IsTopicSubscribed(string topic)
    {
        lock (_subscribedTopics) return _subscribedTopics.Count == 0 || _subscribedTopics.Contains(topic);
    }

    /// <summary>
    /// 宿主能力 API Bus（ADR-0019 §2 调用时刻 / #162）：Ready 后模块上行 method 请求经此路由
    /// （能力授权 + 宿主能力实现 + 审计）。null = 未接 Bus（-32601 显形）。
    /// </summary>
    public ModuleApiBus? ApiBus { get; set; }

    public ModuleSidecarHost(string exePath, string arguments, string? workingDir = null)
    {
        _startInfo = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = arguments,
            WorkingDirectory = workingDir ?? Path.GetDirectoryName(exePath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
    }

    /// <summary>崩溃时 stderr 末尾的行（快照）。</summary>
    public string[] StderrTailLines() => _stderrTail.ToArray();

    /// <summary>
    /// 启动进程并完成 initialize 握手。成功 → Ready；任何失败抛
    /// <see cref="ModuleSidecarException"/>（进程已被回收，不留孤儿）。
    /// </summary>
    public async Task StartAsync(int handshakeTimeoutMs = 5000)
    {
        if (Interlocked.CompareExchange(ref _state, (int)ModuleRuntimeState.Starting, (int)ModuleRuntimeState.NotStarted)
            != (int)ModuleRuntimeState.NotStarted)
            throw new ModuleSidecarException(SidecarFailureKind.ProtocolViolation,
                "StartAsync 已调用过", ModuleSidecarException.DefaultRecoverable(SidecarFailureKind.ProtocolViolation));

        try
        {
            try
            {
                _proc = Process.Start(_startInfo)
                    ?? throw new ModuleSidecarException(SidecarFailureKind.SidecarSpawnFailed,
                        "Process.Start 返回 null", recoverable: true);
            }
            catch (Exception ex) when (ex is not ModuleSidecarException)
            {
                throw new ModuleSidecarException(SidecarFailureKind.SidecarSpawnFailed,
                    $"启动失败：{ex.Message}", recoverable: true);
            }
            _stdin = _proc.StandardInput;
            _reaper.Attach(_proc);   // kill-on-close：宿主（本进程）无论怎么死，内核连带回收模块

            _ = Task.Run(() => PumpStdout(_proc));
            _ = Task.Run(() => PumpStderr(_proc));
            _proc.Exited += (_, _) => OnExited(_proc.ExitCode);
            _proc.EnableRaisingEvents = true;

            await HandshakeAsync(handshakeTimeoutMs).ConfigureAwait(false);
            Volatile.Write(ref _state, (int)ModuleRuntimeState.Ready);
        }
        catch (ModuleSidecarException ex)
        {
            KillProc();
            RaiseFault(ex);
            throw;
        }
        catch
        {
            KillProc();
            throw;
        }
    }

    /// <summary>
    /// 调用一个模块方法。成功回 result；模块回 error / 边界失败 / 超时 → 抛
    /// （业务失败与边界失败在此分流 —— 轴一）。
    /// </summary>
    public async Task<ModuleReply> InvokeAsync(string method, object? parameters, int timeoutMs = 10000)
    {
        if (State != ModuleRuntimeState.Ready)
            throw new ModuleSidecarException(SidecarFailureKind.ProtocolViolation,
                $"模块不在 Ready（当前 {State}）", recoverable: false);
        if (_proc == null || _stdin == null)
            throw new ModuleSidecarException(SidecarFailureKind.Exited, "进程句柄缺失", recoverable: true);

        var id = "r" + Interlocked.Increment(ref _idSeq);
        var tcs = new TaskCompletionSource<ModuleReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            WriteFrameAsync(new
            {
                jsonrpc = "2.0",
                id,
                method,
                @params = parameters,
            });

            var done = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs)).ConfigureAwait(false);
            if (done != tcs.Task)
                throw new ModuleSidecarException(SidecarFailureKind.InvokeTimeout,
                    $"{method} 在 {timeoutMs}ms 内无终态", recoverable: true);

            // 硬规则 1/3：模块回的 error 是**业务失败**（跑了并失败），与边界失败（异常）严格分流，
            // 与"空结果"严格分流 —— 保真传给调用方（未来的 ApiBus）按码段映射 UI。
            // await 而非 .Result：pending 以异常完成时不许包一层 AggregateException。
            return await tcs.Task;
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    // ---------- 握手 ----------

    /// <summary>
    /// 等 modules 的第一帧 initialize（ADR-0018 §3：**模块先发**，宿主校验后回 result）。
    /// 校验点：协议版本、moduleId 非空。任何不合规 = <see cref="SidecarFailureKind.HandshakeRejected"/>（确定性，重试无意义）。
    /// </summary>
    private async Task HandshakeAsync(int timeoutMs)
    {
        var awaiter = new TaskCompletionSource<InitFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        _initAwaiter = awaiter;
        try
        {
            var done = await Task.WhenAny(awaiter.Task, Task.Delay(timeoutMs)).ConfigureAwait(false);
            if (done != awaiter.Task)
                throw new ModuleSidecarException(SidecarFailureKind.HandshakeTimeout,
                    $"initialize 在 {timeoutMs}ms 内未到达（模块必须先发第一帧）", recoverable: true,
                    string.Join("\n", StderrTailLines()));

            // OnRequest 判为非 initialize 帧 / 进程握手期死亡时，异常在这里重抛
            // （用 await 而非 .Result —— 后者会把 ModuleSidecarException 包进 AggregateException）
            var init = await awaiter.Task;

            if (init.ProtocolVersion != ProtocolVersion)
                throw new ModuleSidecarException(SidecarFailureKind.HandshakeRejected,
                    $"协议版本不符：期望 {ProtocolVersion}，模块报 {init.ProtocolVersion ?? "（缺失）"}",
                    recoverable: false, string.Join("\n", StderrTailLines()));
            if (string.IsNullOrWhiteSpace(init.ModuleId))
                throw new ModuleSidecarException(SidecarFailureKind.HandshakeRejected,
                    "initialize 缺少 moduleId", recoverable: false, string.Join("\n", StderrTailLines()));

            _moduleId = init.ModuleId!;
            DeclaredCapabilities = init.Capabilities;
            ProvidedCapabilities = init.Provides;
            DeclaredSupersedes = init.Supersedes;

            // 能力子集校验（ADR-0019 §2 握手时刻）：未挂校验器 = 不校验（FakeModule 等测试夹具）
            CapabilityValidator?.Invoke(DeclaredCapabilities, ProvidedCapabilities, DeclaredSupersedes);

            WriteFrameAsync(new { jsonrpc = "2.0", id = init.Id, result = (object)new { protocolVersion = ProtocolVersion } });
        }
        finally
        {
            _initAwaiter = null;
        }
    }

    // ---------- 帧泵 ----------

    private async Task PumpStdout(Process proc)
    {
        try
        {
            while (await proc.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
                await OnFrameAsync(line).ConfigureAwait(false);
        }
        catch { /* 进程退出时读流会炸 —— 正常路径，Exited 事件兜 pending */ }
    }

    private async Task OnFrameAsync(string line)
    {
        System.Text.Json.JsonDocument doc;
        try { doc = System.Text.Json.JsonDocument.Parse(line); }
        catch
        {
            // stdout 上的非 JSON 行 = 协议破坏（stderr 才是诊断通道）。记录但不炸 ——
            // 若模块反复污染 stdout，invoke 会以 Timeout 显形（硬规则 2 的兜底面）。
            SideDesk.Framework.RuntimeLog.Debug("Modules", $"[sidecar] stdout 非 JSON 行（协议破坏）：{Truncate(line)}");
            return;
        }

        var root = doc.RootElement;

        // 带 method = 模块上行的请求/通知（initialize 握手、未来的 event(topic,payload)）
        if (root.TryGetProperty("method", out var methodEl))
        {
            await OnRequestAsync(root, methodEl.GetString()).ConfigureAwait(false);
            return;
        }

        if (root.TryGetProperty("id", out var idEl))
        {
            var id = idEl.GetString() ?? "";
            if (!_pending.TryGetValue(id, out var tcs))
            {
                // 未知 id：协议破坏（可能超时后迟到）。不完成任何 pending —— 各自的超时兜底。
                SideDesk.Framework.RuntimeLog.Debug("Modules", $"[sidecar] 未知响应 id {id}（迟到/伪造）");
                return;
            }
            if (root.TryGetProperty("error", out var err))
            {
                // 业务失败（轴一右侧）：code/message/data 保真上抛 —— 调用方按码段映射 UI。
                tcs.TrySetResult(new ModuleReply
                {
                    IsError = true,
                    ErrorCode = err.TryGetProperty("code", out var c) ? c.GetInt32() : 0,
                    ErrorMessage = err.TryGetProperty("message", out var m) ? (m.GetString() ?? "") : "",
                    ErrorData = err.TryGetProperty("data", out var d) ? d.Clone() : null,
                });
                return;
            }
            tcs.TrySetResult(new ModuleReply
            {
                IsError = false,
                Result = root.TryGetProperty("result", out var r) ? r.Clone() : (System.Text.Json.JsonElement?)null,
            });
            return;
        }

        // 既无 method 也无 id：残缺帧。记录，不炸。
        SideDesk.Framework.RuntimeLog.Debug("Modules", $"[sidecar] 残缺帧（无 method 无 id）：{Truncate(line)}");
    }

    private async Task OnRequestAsync(System.Text.Json.JsonElement root, string? method)
    {
        // 无 id = 通知（事件，ADR-0018 §1：event(topic,payload)）。ApiBus 批次在此扩能力。
        if (!(root.TryGetProperty("id", out var idEl) && idEl.ValueKind == System.Text.Json.JsonValueKind.String))
        {
            // 命令声明（ADR-0031 P2）：commands.declare → CommandsDeclared 事件（Router 接总线）
            if (method == "commands.declare")
            {
                var decls = ParseCommandDecls(root);
                if (decls is { Count: > 0 })
                {
                    try { CommandsDeclared?.Invoke(decls); }
                    catch (Exception ex)
                    {
                        SideDesk.Framework.RuntimeLog.Debug("Modules", $"[sidecar] CommandsDeclared 订阅者异常（不炸泵）：{ex.Message}");
                    }
                }
                else
                {
                    SideDesk.Framework.RuntimeLog.Debug("Modules", $"[sidecar] commands.declare 无有效声明（忽略）");
                }
                return;
            }

            if (root.TryGetProperty("params", out var np) && np.ValueKind == System.Text.Json.JsonValueKind.Object
                && np.TryGetProperty("topic", out var tp) && tp.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                var payload = np.TryGetProperty("payload", out var pp) ? pp.Clone() : (System.Text.Json.JsonElement?)null;
                var topic = tp.GetString()!;
                if (!IsTopicSubscribed(topic))
                {
                    SideDesk.Framework.RuntimeLog.Debug("Modules", $"[sidecar] 事件 {topic} 未订阅（静默丢弃）");
                    return;
                }
                try { EventReceived?.Invoke(topic, payload); }
                catch (Exception ex)
                {
                    SideDesk.Framework.RuntimeLog.Debug("Modules", $"[sidecar] 事件订阅者异常（不炸泵）：{ex.Message}");
                }
            }
            else
            {
                SideDesk.Framework.RuntimeLog.Debug("Modules", $"[sidecar] 通知 {method}（无 topic，忽略）");
            }
            return;
        }

        // 握手窗口：这一帧就是候选的第一帧
        if (_initAwaiter is { } awaiter)
        {
            if (method != "initialize")
            {
                awaiter.TrySetException(new ModuleSidecarException(SidecarFailureKind.HandshakeRejected,
                    $"模块第一帧是 {method}，不是 initialize（ADR-0018 §3）", recoverable: false,
                    string.Join("\n", StderrTailLines())));
                return;
            }
            awaiter.TrySetResult(ParseInitFrame(root));   // 校验与回包在 HandshakeAsync
            return;
        }

        // Ready 后模块仍上行请求：经 API Bus 路由（能力授权 + 宿主能力实现，ADR-0019 §2
        // 调用时刻 / #162）。未挂 Bus（旧测试）→ 维持 -32601 让模块侧立刻显形。
        if (State == ModuleRuntimeState.Ready)
        {
            var reqId = idEl.GetString() ?? "";
            if (ApiBus == null)
            {
                WriteFrameAsync(new
                {
                    jsonrpc = "2.0",
                    id = reqId,
                    error = new { code = -32601, message = "宿主暂不提供 method 调用（能力总线属后续批次）" },
                });
                return;
            }

            var args = root.TryGetProperty("params", out var rp) && rp.ValueKind == System.Text.Json.JsonValueKind.Object
                ? (System.Text.Json.JsonElement?)rp.Clone()
                : System.Text.Json.JsonDocument.Parse("null").RootElement;
            var result = await ApiBus.InvokeAsync(ModuleId, DeclaredCapabilities, method!, args,
                ModuleTrustTier.Trusted).ConfigureAwait(false);

            // 线上形状按契约（小写）：result 直接是内容本体（ADR-0020——不要把 C# record 原样序列化）
            if (result.Ok)
                WriteFrameAsync(new { jsonrpc = "2.0", id = reqId, result = result.Result });
            else
                WriteFrameAsync(new
                {
                    jsonrpc = "2.0",
                    id = reqId,
                    error = new { code = result.ErrorCode, message = result.ErrorMessage },
                });
            return;
        }

        SideDesk.Framework.RuntimeLog.Debug("Modules", $"[sidecar] 非握手期收到请求 {method}，丢弃");
    }

    private async Task PumpStderr(Process proc)
    {
        try
        {
            while (await proc.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                _stderrTail.Enqueue(line);
                while (_stderrTail.Count > StderrTailCapacity) _stderrTail.TryDequeue(out _);
            }
        }
        catch { }
    }

    /// <summary>
    /// 解析 commands.declare 通知帧：params.commands = [{name, description?, paramsSchema?}]。
    /// 坏条目跳过（缺 name / 非法形态），全坏返回 null —— 声明校验的终判在 CommandBus.Declare（name_invalid 只记审计）。
    /// </summary>
    private static List<ModuleCommandDecl>? ParseCommandDecls(System.Text.Json.JsonElement root)
    {
        if (!root.TryGetProperty("params", out var p) || p.ValueKind != System.Text.Json.JsonValueKind.Object
            || !p.TryGetProperty("commands", out var cmds) || cmds.ValueKind != System.Text.Json.JsonValueKind.Array)
            return null;
        List<ModuleCommandDecl>? decls = null;
        foreach (var c in cmds.EnumerateArray())
        {
            if (c.ValueKind != System.Text.Json.JsonValueKind.Object
                || !c.TryGetProperty("name", out var n) || n.ValueKind != System.Text.Json.JsonValueKind.String)
                continue;
            decls ??= new List<ModuleCommandDecl>();
            decls.Add(new ModuleCommandDecl(
                n.GetString()!,
                c.TryGetProperty("description", out var d) && d.ValueKind == System.Text.Json.JsonValueKind.String
                    ? d.GetString()! : "",
                c.TryGetProperty("paramsSchema", out var s) && s.ValueKind == System.Text.Json.JsonValueKind.Object
                    ? s.Clone() : null));
        }
        return decls;
    }

    private void WriteFrameAsync(object frame)
    {
        var line = System.Text.Json.JsonSerializer.Serialize(frame);
        lock (_stdin!)
        {
            _stdin.WriteLine(line);
            _stdin.Flush();
        }
    }

    // ---------- 退出 ----------

    private void OnExited(int exitCode)
    {
        Volatile.Write(ref _state, (int)ModuleRuntimeState.Exited);
        // 硬规则 2：进程死亡时所有 pending 以边界失败完成 —— 半路死亡是被检出的状态。
        var tail = string.Join("\n", StderrTailLines());
        foreach (var kv in _pending)
            kv.Value.TrySetException(new ModuleSidecarException(SidecarFailureKind.Exited,
                $"模块进程退出（code {exitCode}），{kv.Key} 无终态", recoverable: true, tail));
        // 握手期死亡同样按 Exited 显形 —— 不能让它落到 HandshakeTimeout（那是"活着但沉默"的名字）
        _initAwaiter?.TrySetException(new ModuleSidecarException(SidecarFailureKind.Exited,
            $"模块进程在握手期退出（code {exitCode}）", recoverable: true, tail));
        RaiseFault(new ModuleSidecarException(SidecarFailureKind.Exited,
            $"模块进程退出（code {exitCode}）", recoverable: true, tail));
        Exited?.Invoke(exitCode);
    }

    private void KillProc()
    {
        try { if (_proc is { HasExited: false }) _proc.Kill(entireProcessTree: true); } catch { }
        try { _proc?.Dispose(); } catch { }
        _proc = null;
    }

    private static string Truncate(string s) => s.Length <= 200 ? s : s[..200] + "…";

    /// <summary>把边界失败广播给观察者（ADR-0027）。订阅者异常只记日志 —— 广播不该炸宿主。</summary>
    private void RaiseFault(ModuleSidecarException ex)
    {
        try { Faulted?.Invoke(ModuleFault.From(ex)); }
        catch (Exception inner)
        {
            SideDesk.Framework.RuntimeLog.Warn("Modules", $"[sidecar] Faulted 订阅者异常（忽略）：{inner.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // 宿主主动释放也是「进程退出」：显式走一次终态广播（pending 兜底 + Faulted/Exited）。
        // 不依赖 Process.Exited —— Kill 后紧跟 Dispose 可能吞掉待发事件，观察者（池/命令路由）
        // 必须确定收到摘除信号（ADR-0031 P2：provider_gone 终态是硬规则）。
        // 失败路径（StartAsync catch）已单独 RaiseFault，且彼时非 Ready，不会重复广播。
        var wasReady = State == ModuleRuntimeState.Ready;
        KillProc();
        if (wasReady) OnExited(0);
        _reaper.Dispose();
    }

    /// <summary>SidecarReaper 是 internal（给 gateway 单例用的 static 作业）—— 同程序集内复用，
    /// 包一层可释放语义。</summary>
    private sealed class SidecarReaperProxy : IDisposable
    {
        public void Attach(Process p) => SideDesk.Services.AgentGateway.SidecarReaper.Attach(p);
        public void Dispose() { /* 作业由 gateway 侧单例持有，生命周期同进程 */ }
    }
}
