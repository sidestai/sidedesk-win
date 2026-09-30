using System.Text.Json;

namespace PomodoroSidecar;

/// <summary>
/// 番茄钟计时引擎（契约见 contracts/pomodoro/v1/）：倒计时、阶段切换、完成计数与跨天清零、
/// 自动开始下一阶段、阶段结束检测 —— 计时业务全在模块侧；宿主只做镜像/持久化/提醒/UI。
///
/// <para>线程模型：一个 <see cref="Timer"/> 每秒推进（不再运行时空转返回），
/// stdin 派发与定时器回调都经 <see cref="_sync"/> 串行化 —— 状态跃迁与事件帧不会交错。</para>
///
/// <para>剩余时间用**墙钟差值**计算（<see cref="_startedAt"/>），与旧实现
/// <c>PomodoroSettings.GetRemaining</c> 同语义：宿主崩溃/挂起恢复后按真实流逝时间收敛。</para>
/// </summary>
internal sealed class PomodoroEngine : IDisposable
{
    private const string Work = "Work";
    private const string ShortBreak = "ShortBreak";
    private const string LongBreak = "LongBreak";

    private readonly object _sync = new();
    private readonly Timer _tickTimer;
    private readonly Action<JsonElement> _emitState;

    private int _workMin = 25;
    private int _shortMin = 5;
    private int _longMin = 15;
    private int _interval = 4;
    private bool _autoStart;

    private string _mode = Work;
    private bool _isRunning;
    private double _remaining = 25 * 60;
    private double _total = 25 * 60;
    private int _completed;
    private string _completedDate = Today();

    private DateTimeOffset? _startedAt;
    private double _remainingAtStart;

    // 空闲退出（ADR-0018 §5，契约 config.set 的可选 idleExitSeconds）：非运行态且
    // 无任何 stdin 流量超过阈值 → 自退出（exit 0，宿主按干净退出分类，快照保留待重放）。
    // 运行中永不空闲退出——计时语义不因空闲被打断。
    private int _idleExitSeconds = 600;
    private DateTimeOffset _lastActivity = DateTimeOffset.Now;

    /// <summary>空闲退出回调（Program 接 Environment.Exit(0)）。</summary>
    private readonly Action _onIdleExit;

    /// <param name="emitState">事件出口（实现负责写帧与线程安全）；构造后即可能被调用。</param>
    /// <param name="onIdleExit">空闲退出回调；缺省直接 exit 0（宿主按干净退出分类）。</param>
    public PomodoroEngine(Action<JsonElement> emitState, Action? onIdleExit = null)
    {
        _emitState = emitState;
        _onIdleExit = onIdleExit ?? (() => Environment.Exit(0));
        _tickTimer = new Timer(_ => OnTick(), null, 1000, 1000);
    }

    /// <summary>标记有 stdin 流量（每个请求帧调用）——空闲窗口由此起算。</summary>
    public void Touch() { lock (_sync) _lastActivity = DateTimeOffset.Now; }

    public void Dispose() => _tickTimer.Dispose();

    private static string Today() => DateTime.Now.ToString("yyyy-MM-dd");

    private double FullSeconds(string mode) => mode switch
    {
        ShortBreak => _shortMin * 60,
        LongBreak => _longMin * 60,
        _ => _workMin * 60,
    };

    private double CalcRemaining()
    {
        if (!_isRunning || _startedAt is not { } started) return Math.Max(0, _remaining);
        return Math.Max(0, _remainingAtStart - (DateTimeOffset.Now - started).TotalSeconds);
    }

    // ---------- 方法派发（全部在锁内调用；返回 result 的 state） ----------

    public object ApplyConfig(JsonElement p)
    {
        _workMin = RequireInt(p, "workMinutes", 1, 180);
        _shortMin = RequireInt(p, "shortBreakMinutes", 1, 60);
        _longMin = RequireInt(p, "longBreakMinutes", 1, 120);
        _interval = RequireInt(p, "longBreakInterval", 1, 24);
        _autoStart = p.GetProperty("autoStartNext").GetBoolean();
        _completed = p.GetProperty("completedCount").GetInt32();
        if (_completed < 0) throw new SidecarDomainException(1002, "invalid_config", "@pomodoro.errorInvalidConfig");
        _completedDate = p.GetProperty("completedDate").GetString() ?? Today();
        // 可选：空闲退出阈值（host 不发即保持当前值；缺省 600s）
        if (p.TryGetProperty("idleExitSeconds", out var idle))
        {
            _idleExitSeconds = idle.GetInt32();
            if (_idleExitSeconds < 1 || _idleExitSeconds > 86400)
                throw new SidecarDomainException(1002, "invalid_config", "@pomodoro.errorInvalidConfig");
        }
        _lastActivity = DateTimeOffset.Now;

        if (!_isRunning)
        {
            // 空闲时改配置 → 剩余时间随新模式全长（与旧设置对话框行为一致）
            _total = FullSeconds(_mode);
            _remaining = _total;
        }
        else
        {
            // 运行中改配置：总长更新，剩余收敛到新总长内（阶段结束判定不受影响）
            _total = FullSeconds(_mode);
            _remaining = Math.Min(CalcRemaining(), _total);
            _remainingAtStart = _remaining;
            _startedAt = DateTimeOffset.Now;
        }
        return Snapshot();
    }

    public object Arm(JsonElement p)
    {
        var mode = RequireMode(p);
        var remaining = p.GetProperty("remainingSeconds").GetDouble();
        if (remaining < 0) throw new SidecarDomainException(1002, "invalid_config", "@pomodoro.errorInvalidConfig");
        _mode = mode;
        _total = FullSeconds(mode);
        _remaining = Math.Min(remaining, _total);
        SetRunning(p.GetProperty("run").GetBoolean());
        return Snapshot();
    }

    public object Start()
    {
        if (!_isRunning)
        {
            if (_remaining <= 0) _remaining = _total;   // 与旧实现一致：归零后启动 = 本模式重来
            SetRunning(true);
        }
        return Snapshot();
    }

    public object Pause()
    {
        if (_isRunning) SetRunning(false);
        return Snapshot();
    }

    public object Reset()
    {
        SetRunning(false);
        _total = FullSeconds(_mode);
        _remaining = _total;
        return Snapshot();
    }

    public object SetMode(JsonElement p)
    {
        var mode = RequireMode(p);
        SetRunning(false);
        _mode = mode;
        _total = FullSeconds(mode);
        _remaining = _total;
        return Snapshot();
    }

    // ---------- 内部跃迁 ----------

    private void SetRunning(bool run)
    {
        if (run == _isRunning) return;   // 已在目标态：不重布防（运行中重复 start 不重置起点）
        if (run)
        {
            _remainingAtStart = _remaining;
            _startedAt = DateTimeOffset.Now;
            _isRunning = true;
        }
        else
        {
            _remaining = CalcRemaining();   // 结算剩余（暂停语义，与旧实现一致）
            _startedAt = null;
            _isRunning = false;
        }
    }

    private void OnTick()
    {
        lock (_sync)
        {
            // 空闲退出（ADR-0018 §5）：非运行态且超过阈值 → 自退出；运行中永不（计时语义优先）
            if (!_isRunning)
            {
                if ((DateTimeOffset.Now - _lastActivity).TotalSeconds > _idleExitSeconds) _onIdleExit();
                return;
            }
            _lastActivity = DateTimeOffset.Now;
            var remaining = CalcRemaining();
            if (remaining > 0)
            {
                _remaining = remaining;
                _emitState(SnapshotElement());
                return;
            }
            PhaseEnd();
        }
    }

    /// <summary>阶段结束：计数（含跨天清零）→ 决定下一阶段 → 按 autoStartNext 落位。</summary>
    private void PhaseEnd()
    {
        var endedMode = _mode;
        if (endedMode == Work)
        {
            var today = Today();
            if (_completedDate != today) { _completedDate = today; _completed = 0; }   // EnsureTodayCount 语义
            _completed++;
        }

        var next = endedMode == Work
            ? (_completed % Math.Max(1, _interval) == 0 ? LongBreak : ShortBreak)
            : Work;

        _mode = next;
        _total = FullSeconds(next);
        _remaining = _total;
        _startedAt = null;
        _isRunning = false;

        if (_autoStart)
        {
            _remainingAtStart = _remaining;
            _startedAt = DateTimeOffset.Now;
            _isRunning = true;
        }

        _emitState(SnapshotElement(phaseEnded: true, endedMode: endedMode));
    }

    // ---------- 形状 ----------

    /// <summary>方法 result 里的 State（phaseEnded 只属于事件帧，结果里恒 false）。</summary>
    public object Snapshot() => new
    {
        mode = _mode,
        isRunning = _isRunning,
        remainingSeconds = Math.Round(CalcRemaining(), 3),
        totalSeconds = _total,
        completedCount = _completed,
        completedDate = _completedDate,
        phaseEnded = false,
    };

    private JsonElement SnapshotElement(bool phaseEnded = false, string? endedMode = null) =>
        JsonSerializer.SerializeToElement(new
        {
            mode = _mode,
            isRunning = _isRunning,
            remainingSeconds = Math.Round(CalcRemaining(), 3),
            totalSeconds = _total,
            completedCount = _completed,
            completedDate = _completedDate,
            phaseEnded,
            endedMode,
        });

    // ---------- 校验（领域错误 1000–1999 段，data 三约定见契约 errors schema） ----------

    private static int RequireInt(JsonElement p, string name, int min, int max)
    {
        var v = p.GetProperty(name).GetInt32();
        if (v < min || v > max) throw new SidecarDomainException(1002, "invalid_config", "@pomodoro.errorInvalidConfig");
        return v;
    }

    private string RequireMode(JsonElement p)
    {
        var m = p.GetProperty("mode").GetString();
        if (m is not (Work or ShortBreak or LongBreak))
            throw new SidecarDomainException(1001, "invalid_mode", "@pomodoro.errorInvalidMode");
        return m;
    }
}

/// <summary>模块业务失败（JSON-RPC error 走这边，不是边界失败 —— 轴一右侧）。</summary>
internal sealed class SidecarDomainException(int code, string kind, string userMessage)
    : Exception(kind)
{
    public int Code { get; } = code;
    public string Kind { get; } = kind;
    public string UserMessage { get; } = userMessage;
}
