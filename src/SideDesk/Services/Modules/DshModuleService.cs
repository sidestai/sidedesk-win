using System;
using System.IO;
using SideDesk.Contracts;
using System.Threading.Tasks;

namespace SideDesk.Services.Modules;

/// <summary>
/// DSH 模块卡片的边车运行器（ADR-0018 §5 懒激活：卡片首次渲染才 spawn）。
/// 把 DeepSeek DSH 桌面版纳管为状态卡：探测（dsh.scan）/启动聚焦（dsh.open），业务全在
/// 模块侧（contracts/dsh/v1/）——DSH 应用本身不被宿主管理，网关 dsh 通道（#175）是它的
/// 另一条独立集成线。
///
/// <para><b>生命周期</b>：与番茄钟同款退避/熔断；无周期事件（模块无 tick），状态只随
/// scan/open 跃迁。Exited → <see cref="DshSnapshot.Failure"/> 降级态 + 手动重试。
/// 模块无状态：重连 = 再来一次 <c>dsh.scan</c>（真实状态在文件系统与进程表里）。</para>
/// </summary>
public sealed class DshModuleService : IDisposable
{
    /// <summary>产物落位约定（DshSidecar.csproj OutputPath 打进主 bin）。双路定位同 PomodoroModuleService。</summary>
    public static string ExePath => ResolveExePath();

    private readonly DshSnapshot _snap = new();
    private readonly SidecarBackoffPolicy _backoff = new();
    private ModuleSidecarHost? _host;
    private ModuleRuntimePool? _pool;
    private int _started;
    private int _consecutiveFailures;
    private volatile bool _circuitOpen;
    private int _retryPending;
    private volatile bool _disposed;

    /// <summary>可测性接缝（ADR-0003 模式：必须是属性——ref 程序集剥字段）。默认真实产物路径。</summary>
    internal static Func<string> ExePathProvider { get; set; } = ResolveExePath;

    /// <summary>spawn 参数接缝（测试用：宿主硬编码空 args，测试宿主经 powershell -File 夹具需要传参）。</summary>
    internal static Func<string> ArgsProvider { get; set; } = () => "";

    private static string ResolveExePath()
    {
        var direct = Path.Combine(AppContext.BaseDirectory,
            "modules", "DshSidecar", "DshSidecar.exe");
        if (File.Exists(direct)) return direct;

        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "SideDesk.slnx")))
            dir = Directory.GetParent(dir)?.FullName;
        if (dir != null)
            foreach (var cfg in new[] { "Debug", "Release" })
            {
                var candidate = Path.Combine(dir, "src", "SideDesk", "bin", cfg,
                    "net10.0-windows10.0.19041", "modules", "DshSidecar", "DshSidecar.exe");
                if (File.Exists(candidate)) return candidate;
            }
        return direct;   // 双路皆无 → 保持原报错信息（产物缺失指主 bin 路径）
    }

    /// <summary>快照/状态变化（scan/open 落点后）。**后台线程触发** —— 订阅方负责切 UI 线程。</summary>
    public event Action? MirrorChanged;

    /// <summary>快照（就地可变，读取方在 UI 线程上读）。</summary>
    public DshSnapshot Snapshot => _snap;

    public DshModuleService() { }

    /// <summary>
    /// 拉起边车并完成首次 scan（幂等：已 Ready 时直接返回）。失败抛
    /// <see cref="ModuleSidecarException"/>，降级原因同时进 <see cref="DshSnapshot.Failure"/>。
    /// </summary>
    public async Task EnsureStartedAsync(int handshakeTimeoutMs = 15000)
    {
        if (Interlocked.CompareExchange(ref _started, 1, 0) == 1 && _snap.Ready)
            return;
        try
        {
            ReleaseHost();
            var exePath = ExePathProvider();
            if (!File.Exists(exePath))
                throw new ModuleSidecarException(SidecarFailureKind.SidecarSpawnFailed,
                    $"模块产物缺失：{exePath}", recoverable: true);

            // 池（ADR-0027）：授权种子 / 能力总线 / 握手期能力校验 / 失败审计统一由池接线 ——
            // 这三样此前在两个模块服务里逐字重复（ADR-0019 §5「同判据两实现」）。
            var pool = ModuleRuntimePool.Current;
            var host = pool.Acquire<ModuleSidecarHost>(new ModuleRuntimeSpec
            {
                ModuleId = DshContract.ModuleId,
                Tier = ModuleTrustTier.Trusted,
                SeedGrantFamilies = DshContract.Capabilities,
                Create = () =>
                {
                    var h = new ModuleSidecarHost(exePath, ArgsProvider(), Path.GetDirectoryName(exePath));
                    h.EventReceived += OnEvent;
                    h.Exited += _ => OnExited("模块进程退出");
                    return h;
                },
            });
            try
            {
                await host.StartAsync(handshakeTimeoutMs).ConfigureAwait(false);
            }
            catch
            {
                // 失败即归还配额：池记着一个永远起不来的实例，会白占一个名额（ADR-0027 §配额）
                pool.Release(host);
                throw;
            }
            _pool = pool;
            _host = host;

            // ---- 首次 scan（握手后的第一个动作，契约约定）----
            await host.InvokeAsync(DshContract.Methods.DshScan, null).ConfigureAwait(false);

            _snap.Failure = null;
            _snap.Ready = true;
            _consecutiveFailures = 0;
            _circuitOpen = false;
            MirrorChanged?.Invoke();
        }
        catch (ModuleSidecarException ex)
        {
            _snap.Ready = false;
            _consecutiveFailures++;
            if (!ex.Recoverable || _backoff.ShouldTrip(_consecutiveFailures))
            {
                _circuitOpen = true;
                _snap.Failure = $"熔断：{_consecutiveFailures} 次启动失败，已停止自动重试（可手动重试）\n{ex.Kind}: {ex.Message}"
                                + (string.IsNullOrEmpty(ex.StderrTail) ? "" : $"\n{ex.StderrTail}");
            }
            else
            {
                _snap.Failure = $"{ex.Kind}: {ex.Message}"
                                + (string.IsNullOrEmpty(ex.StderrTail) ? "" : $"\n{ex.StderrTail}");
                ScheduleRetry();
            }
            MirrorChanged?.Invoke();
            throw;
        }
    }

    /// <summary>
    /// 折叠可见性（ADR-0018 §5）：本模块无"运行中不可撤退"语义（卡片是探测器不是计时器），
    /// 隐藏即主动撤退；可见且未熔断则瞬恢复（重 spawn + scan）。
    /// </summary>
    public void OnPanelVisibility(bool visible)
    {
        if (_disposed) return;
        if (visible)
        {
            if (_started == 1 && !_snap.Ready && !_circuitOpen && _snap.Failure == null)
                _ = Task.Run(async () =>
                {
                    try { await EnsureStartedAsync().ConfigureAwait(false); }
                    catch { /* 仍失败：降级态已记录 */ }
                });
            return;
        }
        if (_snap.Ready) ShutdownKeepSnapshot();
    }

    /// <summary>主动撤退：回收进程、保留快照与干净态。幂等。</summary>
    internal void ShutdownKeepSnapshot()
    {
        if (_host == null) return;
        ReleaseHost();
        _snap.Ready = false;
        _snap.Failure = null;
        MirrorChanged?.Invoke();
        SideDesk.Framework.RuntimeLog.Debug("Modules", "[dsh] 面板不可见，边车主动撤退（快照保留）");
    }

    /// <summary>失败后的退避重试（ADR-0018 §5 Backoff）：延迟递增，_retryPending 防重复排队。</summary>
    private void ScheduleRetry()
    {
        if (_disposed || _circuitOpen) return;
        if (Interlocked.CompareExchange(ref _retryPending, 1, 0) == 1) return;
        var delay = _backoff.NextDelayMs(_consecutiveFailures);
        SideDesk.Framework.RuntimeLog.Debug("Modules", $"[dsh] {delay}ms 后自动重试（第 {_consecutiveFailures + 1} 次尝试）");
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay).ConfigureAwait(false);
                if (_disposed || _circuitOpen) return;
                await EnsureStartedAsync().ConfigureAwait(false);
            }
            catch { /* 失败已记录；下一轮退避在 EnsureStartedAsync 的 catch 里排 */ }
            finally { Interlocked.Exchange(ref _retryPending, 0); }
        });
    }

    /// <summary>降级/熔断后的手动重试出口。手动重试先复位熔断与失败计数。</summary>
    public async Task RestartAsync()
    {
        _circuitOpen = false;
        _consecutiveFailures = 0;
        await EnsureStartedAsync().ConfigureAwait(false);
    }

    // ---------- 动作（UI → 模块；state 事件会推回来） ----------

    /// <summary>重扫（只读探测）。</summary>
    public Task ScanAsync() => InvokeAsync(DshContract.Methods.DshScan);

    /// <summary>启动/聚焦 DSH 桌面版（深链 dsh://open，GUI 单实例幂等）。</summary>
    public Task OpenAsync() => InvokeAsync(DshContract.Methods.DshOpen);

    /// <summary>
    /// dsh.open 并回传落点状态（#494 AI 助手按钮接管用）：宿主按 <c>not_installed</c> 提示用户。
    /// 边车失败/降级时回 <c>null</c>（状态未知）——快照默认态恰为 not_installed，直接读会
    /// 把「边车起不来」误报成「DSH 未安装」，故失败路径显式区分，不提示不误导。
    /// </summary>
    public async Task<string?> OpenWithStateAsync()
    {
        if (!_snap.Ready)
        {
            try { await EnsureStartedAsync().ConfigureAwait(false); }
            catch { return null; }   // 静默: 失败原因已进 Snapshot.Failure，launcher 侧统一记 Warn
        }
        var host = _host;
        if (host == null || !_snap.Ready) return null;
        try
        {
            var reply = await host.InvokeAsync(DshContract.Methods.DshOpen, null).ConfigureAwait(false);
            // dsh.open 的 result = { state }（契约 dsh.methods.schema）；事件帧随后的快照跃迁与之同值
            return reply.Result is { ValueKind: System.Text.Json.JsonValueKind.Object } r
                && r.TryGetProperty("state", out var s)
                ? s.GetString() ?? _snap.State
                : _snap.State;
        }
        catch (ModuleSidecarException)
        {
            return null;   // 静默: 边界失败经 Exited/超时路径显形，此处不重复留痕
        }
    }

    private async Task InvokeAsync(string method)
    {
        // 交互瞬恢复：模块自撤退后首个动作先重放 spawn。
        if (!_snap.Ready)
        {
            try { await EnsureStartedAsync().ConfigureAwait(false); }
            catch { return; }
        }
        var host = _host;
        if (host == null || !_snap.Ready) return;   // 降级态下动作直接无效（UI 按钮已被禁用）
        try { await host.InvokeAsync(method, null).ConfigureAwait(false); }
        catch (ModuleSidecarException) { /* 边界失败走 Exited/超时路径显形，这里不吞不抛 */ }
    }

    // ---------- 事件 → 快照 ----------

    private void OnEvent(string topic, System.Text.Json.JsonElement? payload)
    {
        if (topic != DshContract.EventTopics.State || payload is not { } pl) return;
        try
        {
            var state = pl.GetProperty("state").GetString() ?? _snap.State;
            var detail = pl.TryGetProperty("detail", out var d) && d.ValueKind == System.Text.Json.JsonValueKind.String
                ? d.GetString() : null;
            lock (_snap)
            {
                _snap.State = state;
                _snap.Detail = detail;
            }
            MirrorChanged?.Invoke();
        }
        catch (Exception ex)
        {
            SideDesk.Framework.RuntimeLog.Debug("Modules", $"[dsh] state 事件处理失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 进程退出分类（ADR-0018 §5）：本模块无"运行中"语义，任何退出都按异常退出处理
    /// （降级态 + 退避自动重启；熔断态不自动）。
    /// </summary>
    private void OnExited(string reason)
    {
        _snap.Ready = false;
        var tail = _host?.StderrTailLines();
        _snap.Failure = reason + (tail is { Length: > 0 } ? $"\n{string.Join("\n", tail)}" : "");
        _consecutiveFailures++;
        MirrorChanged?.Invoke();
        if (!_circuitOpen) ScheduleRetry();
    }

    /// <summary>归还运行时给池（释放由池统一做，ADR-0027）。幂等：重复调用与未知实例都安全。</summary>
    private void ReleaseHost()
    {
        if (_host is null) return;
        (_pool ?? ModuleRuntimePool.Current).Release(_host);
        _host = null;
        _pool = null;
    }

    public void Dispose()
    {
        _disposed = true;
        _snap.Ready = false;
        ReleaseHost();
    }
}
