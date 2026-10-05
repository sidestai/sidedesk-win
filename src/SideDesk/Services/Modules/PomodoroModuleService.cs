using System;
using System.IO;
using SideDesk.Contracts;
using System.Threading.Tasks;

namespace SideDesk.Services.Modules;

/// <summary>
/// 一个番茄钟卡片的边车运行器（ADR-0018 §5 **懒激活**：卡片首次渲染才 spawn）。
/// 一卡一边车 —— N 个模块就是 N 个进程，进程隔离的单位是卡片。
///
/// <para><b>镜像回写</b>：模块事件落 <see cref="PomodoroSnapshot"/>，同时镜像进
/// <see cref="SideDesk.Models.PomodoroSettings"/> —— CloudSync / AIToolService 等
/// 既有读者零改动。计时业务全在模块侧（contracts/pomodoro/v1/）。</para>
///
/// <para><b>生命周期</b>：不做退避重启/熔断（ADR-0018 §5 生命周期属后续批次）。
/// Exited → <see cref="PomodoroSnapshot.Failure"/> 降级态 + <see cref="RestartAsync"/> 手动重试。
/// 模块无状态：重连 = 同样的 <c>config.set</c> + <c>timer.arm</c> 现场重放。</para>
/// </summary>
public sealed class PomodoroModuleService : IDisposable
{
    /// <summary>产物落位约定（PomodoroSidecar.csproj OutputPath 打进主 bin）。
    /// 走 ResolveExePath 双路定位——测试宿主进程里 BaseDirectory 是 tests bin，
    /// 直连会错位（可见性生命周期测试踩过）。</summary>
    public static string ExePath => ResolveExePath();

    private readonly PomodoroSnapshot _snap = new();
    private readonly SideDesk.Models.PomodoroSettings _p;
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

    /// <summary>
    /// 产物定位双路：生产 = 主 bin 直连（BaseDirectory 即 SideDesk.exe 所在）；
    /// 测试宿主 = BaseDirectory 是 tests bin——回退到仓库根的 Debug/Release 产物
    /// （定位逻辑与 TestKit.FindRepoRoot 同判据，主工程不引用 TestKit 故内联）。
    /// </summary>
    private static string ResolveExePath()
    {
        var direct = Path.Combine(AppContext.BaseDirectory,
            "modules", "PomodoroSidecar", "PomodoroSidecar.exe");
        if (File.Exists(direct)) return direct;

        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "SideDesk.slnx")))
            dir = Directory.GetParent(dir)?.FullName;
        if (dir != null)
            foreach (var cfg in new[] { "Debug", "Release" })
            {
                var candidate = Path.Combine(dir, "src", "SideDesk", "bin", cfg,
                    "net10.0-windows10.0.19041", "modules", "PomodoroSidecar", "PomodoroSidecar.exe");
                if (File.Exists(candidate)) return candidate;
            }
        return direct;   // 双路皆无 → 保持原报错信息（产物缺失指主 bin 路径）
    }

    /// <summary>阶段结束（参数 = 结束的阶段名，如 "Work"）。**后台线程触发** —— 订阅方负责切 UI 线程。</summary>
    public event Action<string>? PhaseEnded;

    /// <summary>快照/镜像变化（每秒一次，运行中）。**后台线程触发**。</summary>
    public event Action? MirrorChanged;

    public PomodoroModuleService(SideDesk.Models.PomodoroSettings p) => _p = p;

    /// <summary>快照（就地可变，读取方在 UI 线程上读 —— 与数据源 Changed 重求值同节拍）。</summary>
    public PomodoroSnapshot Snapshot => _snap;

    /// <summary>
    /// 拉起边车并重放现场（幂等：已 Ready 时直接返回）。失败抛
    /// <see cref="ModuleSidecarException"/>，降级原因同时进 <see cref="PomodoroSnapshot.Failure"/>。
    /// </summary>
    /// <param name="handshakeTimeoutMs">握手超时。15s：测试宿主经 PowerShell 冷启拉模块时
    /// 实测可超 5s（CI 托管 runner 实证）；生产真 exe 亚秒，放宽只是少一次误判。</param>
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
                ModuleId = PomodoroContract.ModuleId,
                Tier = ModuleTrustTier.Trusted,
                SeedGrantFamilies = PomodoroContract.Capabilities,
                Create = () =>
                {
                    var h = new ModuleSidecarHost(exePath, "", Path.GetDirectoryName(exePath));
                    h.EventReceived += OnEvent;
                    h.Exited += code => OnExited(
                        code == 0 && !_snap.IsRunning ? "空闲退出" : "模块进程退出", code);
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

            // ---- 现场重放（模块无状态，这是唯一的状态来源）----
            await host.InvokeAsync(PomodoroContract.Methods.ConfigSet, new
            {
                workMinutes = _p.WorkMinutes,
                shortBreakMinutes = _p.ShortBreakMinutes,
                longBreakMinutes = _p.LongBreakMinutes,
                longBreakInterval = _p.LongBreakInterval,
                autoStartNext = _p.AutoStartNext,
                completedCount = _p.CompletedCount,
                completedDate = _p.CompletedDate ?? DateTime.Now.ToString("yyyy-MM-dd"),
            }).ConfigureAwait(false);
            var remaining = _p.GetRemaining().TotalSeconds;
            await host.InvokeAsync(PomodoroContract.Methods.TimerArm, new
            {
                mode = _p.Mode,
                remainingSeconds = remaining < 0 ? 0 : remaining,
                run = _p.IsRunning,
            }).ConfigureAwait(false);

            _snap.Failure = null;
            _snap.Ready = true;
            // 成功即复位退避与熔断（ADR-0018 §5：成功后回到正常轮询节奏）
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
                // 不可恢复（版本/协议违约）或连续失败达阈值 → 熔断：停止自动重试，
                // 降级态交用户手动 RestartAsync（ADR-0018 §5 CircuitOpen）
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
    /// 折叠可见性（ADR-0018 §5）：面板隐藏 → 非运行态边车**主动撤退**（Dispose 保留快照，
    /// Failure 置空 = 干净态；不等空闲超时）；面板可见 → !Ready 且未熔断则瞬恢复重放。
    /// 运行中不撤退（计时语义优先——进程回收由引擎空闲退出兜底，运行中永不空闲退出）。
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
        // 隐藏：非运行态且 Ready → 主动撤退
        if (_snap.Ready && !_snap.IsRunning) ShutdownKeepSnapshot();
    }

    /// <summary>主动撤退：回收进程、保留快照与干净态（区别于异常退出的降级态）。幂等。</summary>
    internal void ShutdownKeepSnapshot()
    {
        if (_host == null) return;
        ReleaseHost();
        _snap.Ready = false;
        _snap.Failure = null;
        MirrorChanged?.Invoke();
        SideDesk.Framework.RuntimeLog.Debug("Modules", "[pomodoro] 面板不可见，边车主动撤退（快照保留）");
    }

    /// <summary>失败后的退避重试（ADR-0018 §5 Backoff）：延迟递增，_retryPending 防重复排队。</summary>
    private void ScheduleRetry()
    {
        if (_disposed || _circuitOpen) return;
        if (Interlocked.CompareExchange(ref _retryPending, 1, 0) == 1) return;
        var delay = _backoff.NextDelayMs(_consecutiveFailures);
        SideDesk.Framework.RuntimeLog.Debug("Modules", $"[pomodoro] {_delayMs(delay)} 后自动重试（第 {_consecutiveFailures + 1} 次尝试）");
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

    private static string _delayMs(int ms) => ms >= 1000 ? $"{ms / 1000.0:0.#}s" : $"{ms}ms";

    /// <summary>
    /// 降级/熔断后的手动重试出口（ADR-0018 §6：整卡降级态 + 重试）。
    /// 手动重试**先复位熔断与失败计数**——用户点了就是明确意图，给全新一轮机会。
    /// </summary>
    public async Task RestartAsync()
    {
        _circuitOpen = false;
        _consecutiveFailures = 0;
        await EnsureStartedAsync().ConfigureAwait(false);
    }

    // ---------- 动作（UI → 模块；模块回包不用等 —— state 事件会推回来） ----------

    /// <summary>开始/暂停切换。</summary>
    public Task ToggleAsync() => InvokeAsync(_snap.IsRunning ? PomodoroContract.Methods.TimerPause : PomodoroContract.Methods.TimerStart);

    public Task StartTimerAsync() => InvokeAsync(PomodoroContract.Methods.TimerStart);
    public Task PauseTimerAsync() => InvokeAsync(PomodoroContract.Methods.TimerPause);
    public Task ResetAsync() => InvokeAsync(PomodoroContract.Methods.TimerReset);
    public Task SetModeAsync(string mode) => InvokeAsync(PomodoroContract.Methods.ModeSet, new { mode });

    /// <summary>设置对话框保存后推送新配置（运行中安全：模块按契约收敛剩余时间）。</summary>
    public Task PushConfigAsync() => InvokeAsync(PomodoroContract.Methods.ConfigSet, new
    {
        workMinutes = _p.WorkMinutes,
        shortBreakMinutes = _p.ShortBreakMinutes,
        longBreakMinutes = _p.LongBreakMinutes,
        longBreakInterval = _p.LongBreakInterval,
        autoStartNext = _p.AutoStartNext,
        completedCount = _p.CompletedCount,
        completedDate = _p.CompletedDate ?? DateTime.Now.ToString("yyyy-MM-dd"),
    });

    private async Task InvokeAsync(string method, object? @params = null)
    {
        // 交互瞬恢复（ADR-0018 §5 空闲退出）：模块自撤退后首个动作先重放 spawn。
        // 仍失败（产物缺失/熔断）→ 动作无效即返回——UI 已在降级态显示原因。
        if (!_snap.Ready)
        {
            try { await EnsureStartedAsync().ConfigureAwait(false); }
            catch { return; }
        }
        var host = _host;
        if (host == null || !_snap.Ready) return;   // 降级态下动作直接无效（UI 按钮已被禁用）
        try { await host.InvokeAsync(method, @params).ConfigureAwait(false); }
        catch (ModuleSidecarException) { /* 边界失败走 Exited/超时路径显形，这里不吞不抛 */ }
    }

    // ---------- 事件 → 镜像 ----------

    private void OnEvent(string topic, System.Text.Json.JsonElement? payload)
    {
        if (topic != PomodoroContract.EventTopics.State || payload is not { } pl) return;
        try
        {
            var mode = pl.GetProperty("mode").GetString() ?? _snap.Mode;
            var running = pl.GetProperty("isRunning").GetBoolean();
            var remaining = pl.GetProperty("remainingSeconds").GetDouble();
            var total = pl.GetProperty("totalSeconds").GetDouble();
            var completed = pl.GetProperty("completedCount").GetInt32();
            var completedDate = pl.GetProperty("completedDate").GetString() ?? "";
            var phaseEnded = pl.TryGetProperty("phaseEnded", out var pe) && pe.GetBoolean();
            var endedMode = pl.TryGetProperty("endedMode", out var em) && em.ValueKind == System.Text.Json.JsonValueKind.String
                ? em.GetString() : null;

            lock (_snap)
            {
                _snap.Mode = mode;
                _snap.IsRunning = running;
                _snap.RemainingSeconds = remaining;
                _snap.TotalSeconds = total;
                _snap.CompletedCount = completed;
                _snap.CompletedDate = completedDate;
            }

            // 镜像回写 PomodoroSettings：既有读者（CloudSync/AIToolService）语义不变。
            // 运行中以"事件时刻"为 StartTime 基准 —— GetRemaining 的墙钟差值每秒被下一帧自校正。
            _p.Mode = mode;
            _p.IsRunning = running;
            if (running) { _p.RemainingSeconds = remaining; _p.StartTime = DateTime.Now; }
            else { _p.RemainingSeconds = remaining; _p.StartTime = null; }
            _p.CompletedCount = completed;
            _p.CompletedDate = completedDate;

            MirrorChanged?.Invoke();
            if (phaseEnded) PhaseEnded?.Invoke(endedMode ?? mode);
        }
        catch (Exception ex)
        {
            SideDesk.Framework.RuntimeLog.Debug("Modules", $"[pomodoro] state 事件处理失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 进程退出分类（ADR-0018 §5 空闲退出）：exit 0 且非运行态 = 模块**自撤退**（空闲退出）——
    /// 干净退出：快照保留、Failure 置空、**不重试不降级**，下次交互经 EnsureStartedAsync 重放瞬恢复。
    /// 其余 = 异常退出：降级态 + 退避自动重启。
    /// </summary>
    private void OnExited(string reason, int exitCode)
    {
        var cleanIdle = exitCode == 0 && !_snap.IsRunning;
        _snap.Ready = false;
        if (cleanIdle)
        {
            _snap.Failure = null;
            SideDesk.Framework.RuntimeLog.Debug("Modules", "[pomodoro] 模块空闲自撤退（快照保留，交互时重放）");
            MirrorChanged?.Invoke();
            return;
        }
        var tail = _host?.StderrTailLines();
        _snap.Failure = reason + (tail is { Length: > 0 } ? $"\n{string.Join("\n", tail)}" : "");
        _consecutiveFailures++;
        MirrorChanged?.Invoke();
        // 运行中死亡 = Recoverable（ADR-0018 §6 轴二）→ 退避后自动重启；熔断态不自动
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
