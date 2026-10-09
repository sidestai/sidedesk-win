using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;

namespace SideDesk.Services
{
    /// <summary>
    /// <see cref="KeyboardHookService"/> 的**日志刷新分片**（#472，主文件冻结只减不增）。
    /// <para>
    /// 纪律：**LL 钩子回调内禁止磁盘 I/O**——慢回调会被系统摘钩（GlobalHotkeyService 的 #151
    /// 实证同款）。此前回调直接 <c>File.AppendAllText</c> 且跨天时直接 <c>SaveKeyCount</c>，
    /// 现改为：回调解只把行入内存队列（<see cref="EnqueueLog"/>）、跨天只置脏标记
    /// （<c>_pendingCountSave</c>），由后台定时器每 800ms 批量落盘（<see cref="FlushLogs"/>）。
    /// </para>
    /// <para>隐私闸门（<c>Settings.KeyboardLogEnabled</c>）在入队与落盘两侧都判：关闭时既不占内存也不落盘。</para>
    /// </summary>
    public partial class KeyboardHookService
    {
        private readonly ConcurrentQueue<string> _logQueue = new();
        private int _pendingCountSave;          // 1 = 回调请求落盘计数（跨天时置位，见主文件回调）
        private Timer? _logFlushTimer;

        /// <summary>钩子回调内调用（**零 I/O**）：日志行入内存队列；隐私闸门关闭时连内存都不进。</summary>
        private void EnqueueLog(string line)
        {
            if (((SideDesk.App)System.Windows.Application.Current)?.AppSettings?.KeyboardLogEnabled != true) return;
            _logQueue.Enqueue(line);
        }

        private void StartLogFlusher() => _logFlushTimer ??= new Timer(_ => FlushLogs(), null, 800, 800);

        private void StopLogFlusher()
        {
            _logFlushTimer?.Dispose();
            _logFlushTimer = null;
            FlushLogs();   // 收尾落盘，避免丢最后一秒
        }

        /// <summary>后台线程：批量落盘日志行 + 计数脏标记落盘。异常只记 RuntimeLog，绝不影响钩子。</summary>
        private void FlushLogs()
        {
            try
            {
                if (!_logQueue.IsEmpty
                    && ((SideDesk.App)System.Windows.Application.Current)?.AppSettings?.KeyboardLogEnabled == true)
                {
                    var sb = new System.Text.StringBuilder();
                    while (_logQueue.TryDequeue(out var line)) sb.AppendLine(line);
                    if (sb.Length > 0)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(_logFilePath)!);
                        File.AppendAllText(_logFilePath, sb.ToString());
                    }
                }
                if (Interlocked.Exchange(ref _pendingCountSave, 0) == 1)
                    SaveKeyCount();
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[KeyboardHook] flush failed: {ex.Message}");
            }
        }
    }
}
