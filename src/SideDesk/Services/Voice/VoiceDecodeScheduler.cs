using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace SideDesk.Services.Voice;

/// <summary>
/// 解码任务调度器（ADR-0014）：把"定稿解码"与"中间结果解码"串到**同一条链**上。
///
/// <para><b>为什么必须串行</b>：sherpa-onnx 的 <c>OfflineRecognizer</c> 是单个共享模型实例，
/// 并发 <c>Decode</c> 没有线程安全保证，且本机 <c>NumThreads=4</c> 时并发只会互相饿死。
/// 所以全部解码排一条队列，谁也别抢谁。</para>
///
/// <para><b>两类任务的处置不同</b>：</para>
/// <list type="bullet">
/// <item><b>定稿</b>（<see cref="EnqueueFinal"/>）：永不丢弃、严格保序——丢了就丢字。</item>
/// <item><b>中间结果</b>（<see cref="EnqueuePartial"/>）：同一时刻至多保留**最新一个**未启动任务，
/// 旧的直接丢弃——中间结果的价值随时间衰减，积压只会拖慢定稿。</item>
/// </list>
///
/// <para>另有 <see cref="CancelPartials"/>：新的定稿到达时作废在途的中间结果
/// （它的结论马上会被权威结果覆盖，白跑）。</para>
///
/// <para>无外部依赖，纯调度——单测可用 <c>TaskCompletionSource</c> 探针验证保序与丢弃。</para>
/// </summary>
public sealed class VoiceDecodeScheduler : IDisposable
{
    private sealed class Work
    {
        public required Func<CancellationToken, Task> Job { get; init; }
        public required CancellationToken Token { get; init; }
    }

    private readonly object _gate = new();
    private readonly Queue<Work> _finals = new();
    private Work? _partial;              // 只保留最新一个未启动的中间任务
    private CancellationTokenSource? _partialCts;
    private bool _busy;
    private bool _disposed;

    /// <summary>定稿任务：永不丢弃、按提交顺序串行执行。</summary>
    public void EnqueueFinal(Func<CancellationToken, Task> job)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _finals.Enqueue(new Work { Job = job, Token = CancellationToken.None });
            EnsureWorkerLocked();
        }
    }

    /// <summary>中间结果任务：同一时刻至多保留最新一个未启动任务（旧的丢弃）。</summary>
    public void EnqueuePartial(Func<CancellationToken, Task> job)
    {
        lock (_gate)
        {
            if (_disposed) return;
            // 丢弃上一个未启动的中间任务：它的结论已经过时
            var cts = new CancellationTokenSource();
            _partialCts?.Dispose();
            _partialCts = cts;
            _partial = new Work { Job = job, Token = cts.Token };
            EnsureWorkerLocked();
        }
    }

    /// <summary>作废未启动的中间任务，并向在途中间任务发取消信号（不中断已进入解码的调用——
    /// sherpa-onnx 的 Decode 中途不可打断，取消只保证结果被丢弃）。</summary>
    public void CancelPartials()
    {
        lock (_gate)
        {
            _partial = null;
            try { _partialCts?.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    /// <summary>等待队列排空。超时返回 false（调用方据此报警，但不应据此丢弃已产出的文本）。</summary>
    public async Task<bool> DrainAsync(TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            lock (_gate) { if (IsIdleLocked()) return true; }
            if (sw.Elapsed >= timeout) break;
            await Task.Delay(20).ConfigureAwait(false);
        }
        lock (_gate) return IsIdleLocked();
    }

    private bool IsIdleLocked() => !_busy && _finals.Count == 0 && _partial == null;

    private void EnsureWorkerLocked()
    {
        if (_busy) return;                 // 已有一条链在跑，它会自己接着取
        _busy = true;
        _ = Task.Run(RunLoopAsync);
    }

    private async Task RunLoopAsync()
    {
        while (true)
        {
            Work? w;
            CancellationTokenSource? partialCts = null;
            lock (_gate)
            {
                if (_finals.Count > 0)
                {
                    w = _finals.Dequeue();
                }
                else if (_partial != null)
                {
                    w = _partial;
                    _partial = null;
                    partialCts = _partialCts;
                }
                else
                {
                    _busy = false;         // 队列空：退出，下次入队再拉起
                    return;
                }
            }

            try
            {
                await w.Job(w.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { /* 中间结果被作废：正常路径 */ }
            catch (Exception ex)
            {
                // 单个任务失败不能拖垮整条链——记日志继续（空 catch 是禁忌，故必须留痕）
                Framework.RuntimeLog.Warn("Voice", $"解码任务失败（继续）: {ex.Message}");
            }
            finally
            {
                if (partialCts != null)
                {
                    lock (_gate) { if (ReferenceEquals(_partialCts, partialCts)) { _partialCts = null; } }
                    partialCts.Dispose();
                }
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _finals.Clear();
            _partial = null;
            try { _partialCts?.Cancel(); } catch (ObjectDisposedException) { }
            _partialCts?.Dispose();
            _partialCts = null;
        }
    }
}
