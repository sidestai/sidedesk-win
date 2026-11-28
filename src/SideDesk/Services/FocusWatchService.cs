using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Threading;

namespace SideDesk.Services
{
    /// <summary>外部窗口输入框焦点上下文</summary>
    public class FocusContext
    {
        /// <summary>前台窗口标题</summary>
        public string WindowTitle { get; set; } = "";

        /// <summary>输入框中的文字（尽力读取，可能为空）</summary>
        public string Text { get; set; } = "";
    }

    /// <summary>
    /// 外部输入框焦点监测服务：定时检测前台窗口是否有获得焦点的输入框。
    /// 原生控件（Edit/RichEdit/Scintilla 等）经 GetGUIThreadInfo 快速识别并跨进程读取文本；
    /// 浏览器 / Electron 等自绘界面回落 UIA（FocusedElement + ValuePattern/TextPattern）。
    /// 焦点或内容变化时触发 <see cref="FocusChanged"/>（焦点丢失时传 null）。
    /// 轮询在后台线程执行（WM_GETTEXT 跨进程调用对微信等应用可能阻塞数秒，若在 UI 线程执行会导致整个界面卡顿）；
    /// 跨进程检测（含 UIA）统一经 <see cref="UiaWorker"/> 单 STA 线程串行执行——多线程并发重入 UIA
    /// 会触发 Edge/Chromium 提供程序竞态崩溃（#750）；检测带超时保护，连续超时/故障的进程进入退避期；
    /// 事件经 Dispatcher 回 UI 线程派发。必须在 UI 线程上 Start（用于捕获 Dispatcher）。
    /// </summary>
    public sealed class FocusWatchService
    {
        /// <summary>读取输入框文字的最大长度</summary>
        private const int MaxTextLength = 4000;

        /// <summary>轮询间隔（后台线程，不阻塞 UI）</summary>
        private const int PollIntervalMs = 500;

        /// <summary>单次检测的超时上限（UIA 跨进程调用无内建超时，需外部兜底）</summary>
        private const int DetectTimeoutMs = 1500;

        /// <summary>同一进程连续超时达到此次数后进入退避期</summary>
        private const int TimeoutThreshold = 3;

        /// <summary>退避期时长：期间命中该进程的前台窗口直接跳过检测</summary>
        private static readonly TimeSpan BackoffDuration = TimeSpan.FromSeconds(30);

        // 单例身份交由组合根（ADR-0025）：本类不再自持静态实例；构造放宽到 internal 供
        // Composition/AppBootstrap 登记，消费方经 AppContainer.Resolve 取用（#270 批次 5）

        internal FocusWatchService() { }

        private Timer? _timer;
        private Dispatcher? _dispatcher;
        /// <summary>上次触发状态的签名（null = 无输入框上下文），用于去重避免轮询抖动（仅轮询线程访问）</summary>
        private string? _lastSignature;
        /// <summary>跳过叠跑：上一轮检测未结束时放弃本轮（超时兜底任务可能仍在跑，但不会并发新检测）</summary>
        private int _polling;
        /// <summary>保护以下两个状态字典：Stop() 在 UI 线程清理时可能与在途 Poll()（线程池）并发读写</summary>
        private readonly object _stateLock = new();
        /// <summary>进程连续超时 / UIA 故障计数（访问须持 _stateLock）</summary>
        private readonly Dictionary<uint, int> _timeoutCounts = new();
        /// <summary>进程退避截止时间（访问须持 _stateLock）</summary>
        private readonly Dictionary<uint, DateTime> _backoffUntil = new();
        private readonly uint _selfProcessId = (uint)Environment.ProcessId;

        /// <summary>监测是否运行中</summary>
        public bool IsRunning => _timer != null;

        /// <summary>输入框焦点变化事件（焦点丢失时为 null；经 Dispatcher 在 UI 线程派发）</summary>
        public event Action<FocusContext?>? FocusChanged;

        /// <summary>启动监测（幂等，须在 UI 线程调用以捕获 Dispatcher）</summary>
        public void Start()
        {
            if (_timer != null) return;
            _dispatcher = Dispatcher.CurrentDispatcher;
            _timer = new Timer(_ => Poll(), null, PollIntervalMs, PollIntervalMs);
        }

        /// <summary>停止监测（幂等）。Dispose 不等待在途回调结束（回调可能仍在跑完本轮），
        /// 故状态清理与 Poll 的状态读写共用 _stateLock 互斥，避免与非线程安全字典并发读写。</summary>
        public void Stop()
        {
            var timer = Interlocked.Exchange(ref _timer, null);
            timer?.Dispose();
            _lastSignature = null;
            lock (_stateLock)
            {
                _timeoutCounts.Clear();
                _backoffUntil.Clear();
            }
        }

        /// <summary>单次轮询（后台线程）：检测前台输入框并按签名去重后派发事件</summary>
        private void Poll()
        {
            // 跳过叠跑：上一轮未回来（可能正卡在 UIA 超时兜底里）则放弃本轮
            if (Interlocked.Exchange(ref _polling, 1) == 1) return;
            try
            {
                IntPtr fg = NativeMethods.GetForegroundWindow();
                if (fg == IntPtr.Zero) return;

                NativeMethods.GetWindowThreadProcessId(fg, out uint pid);
                // 前台是 SideDesk 自身窗口时不产生上下文，避免自触发循环
                if (pid == _selfProcessId) return;

                // 退避期内命中已知 UIA 慢响应进程：直接跳过，不再发起跨进程调用
                lock (_stateLock)
                {
                    if (_backoffUntil.TryGetValue(pid, out DateTime until))
                    {
                        if (DateTime.UtcNow < until) return;
                        _backoffUntil.Remove(pid);
                        _timeoutCounts.Remove(pid);
                    }
                }

                FocusContext? ctx = null;
                string? signature = null;
                bool timedOut = false;
                bool faulted = false;

                try
                {
                    // 检测带超时保护：超时后放弃本轮结果，底层 COM 调用无法中止，由工作线程自然返回再继续排队后续调用
                    var outcome = UiaWorker.Run(() => DetectInputBoxCore(fg), DetectTimeoutMs, out object? raw);
                    if (outcome == UiaWorker.Outcome.Ok && raw is DetectResult r)
                    {
                        signature = r.Signature;
                        ctx = r.Context;
                        faulted = r.UiaFault;
                    }
                    else if (outcome == UiaWorker.Outcome.Timeout)
                    {
                        timedOut = true;
                    }
                    else
                    {
                        faulted = true;
                    }
                }
                catch (Exception ex)
                {
                    Framework.RuntimeLog.Debug($"[FocusWatch] 检测调度异常：{ex.GetType().Name}: {ex.Message}");
                }

                // 超时或 UIA 提供程序故障：本轮结果不派发，计入退避计数避免对故障进程高频重试
                if (timedOut || faulted)
                {
                    int count;
                    lock (_stateLock)
                    {
                        count = _timeoutCounts.GetValueOrDefault(pid) + 1;
                        _timeoutCounts[pid] = count;
                        if (count >= TimeoutThreshold)
                            _backoffUntil[pid] = DateTime.UtcNow + BackoffDuration;
                    }
                    Framework.RuntimeLog.Debug($"[FocusWatch] detect {(timedOut ? "timeout" : "uia-fault")} pid={pid}, consecutive={count}");
                    if (count >= TimeoutThreshold)
                        Framework.RuntimeLog.Info($"[FocusWatch] pid={pid} 连续 {count} 次检测超时/故障，退避 {BackoffDuration.TotalSeconds:0} 秒");
                    return;
                }

                lock (_stateLock) { _timeoutCounts.Remove(pid); }

                if (signature == _lastSignature) return;
                _lastSignature = signature;

                var ctxLocal = ctx;
                var dispatcher = _dispatcher;
                if (dispatcher == null)
                {
                    try { FocusChanged?.Invoke(ctxLocal); } catch { }
                }
                else
                {
                    // 事件订阅方（浮动窗显隐等）都要求在 UI 线程执行
                    dispatcher.BeginInvoke(new Action(() =>
                    {
                        try { FocusChanged?.Invoke(ctxLocal); } catch { }
                    }), DispatcherPriority.Background);
                }
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[FocusWatch] 轮询异常：{ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _polling, 0);
            }
        }

        /// <summary>单次检测结果三元组（在 UiaWorker 线程上产出）</summary>
        private sealed class DetectResult
        {
            public string? Signature;
            public FocusContext? Context;
            public bool UiaFault;
        }

        /// <summary>检测前台窗口的焦点输入框；命中时输出上下文与签名，否则签名/上下文为 null（UiaWorker 线程执行）</summary>
        private static DetectResult DetectInputBoxCore(IntPtr fg)
        {
            var result = new DetectResult();

            // 1. 原生控件快速路径
            try
            {
                var info = new NativeMethods.GUITHREADINFO
                {
                    cbSize = (uint)Marshal.SizeOf<NativeMethods.GUITHREADINFO>()
                };
                if (NativeMethods.GetGUIThreadInfo(0, ref info) && info.hwndFocus != IntPtr.Zero)
                {
                    var cls = new StringBuilder(64);
                    NativeMethods.GetClassName(info.hwndFocus, cls, cls.Capacity);
                    if (IsNativeEditClass(cls.ToString()))
                    {
                        string text = ReadControlText(info.hwndFocus);
                        result.Signature = $"native:{info.hwndFocus}|{text}";
                        result.Context = new FocusContext { WindowTitle = GetWindowTitle(fg), Text = text };
                        return result;
                    }
                }
            }
            catch { }

            // 2. UIA 兜底（覆盖 Chrome / Edge / Electron 等自绘输入框）
            try
            {
                var focused = AutomationElement.FocusedElement;
                if (focused != null)
                {
                    var controlType = focused.Current.ControlType;
                    if (controlType == ControlType.Edit || controlType == ControlType.Document)
                    {
                        string text = ReadUiaText(focused);
                        string id;
                        try
                        {
                            id = focused.GetCurrentPropertyValue(AutomationElement.RuntimeIdProperty) is int[] runtimeId
                                ? string.Join(",", runtimeId)
                                : focused.GetHashCode().ToString();
                        }
                        catch { id = focused.GetHashCode().ToString(); }

                        result.Signature = $"uia:{id}|{text}";
                        result.Context = new FocusContext { WindowTitle = GetWindowTitle(fg), Text = text };
                        return result;
                    }
                }
            }
            catch (Exception ex)
            {
                // UIA 元素随时可能失效（ElementNotAvailable）；系统客户端提供程序（UIAutomationClientSideProviders）
                // 在焦点元素消失时也会内部抛 NullReferenceException（提供程序自身竞态缺陷），
                // 此处标记故障交轮询层退避收敛，避免对故障进程每 500ms 高频重试
                result.UiaFault = true;
                Framework.RuntimeLog.Debug($"[FocusWatch] UIA 兜底故障：{ex.GetType().Name}: {ex.Message}");
            }

            return result;
        }

        /// <summary>原生编辑类控件类名判定</summary>
        private static bool IsNativeEditClass(string cls)
        {
            if (string.IsNullOrEmpty(cls)) return false;
            return cls == "Edit" || cls == "TEdit" || cls == "Scintilla"
                || cls.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase)
                || cls.StartsWith("RICHEDIT", StringComparison.Ordinal)
                || cls.StartsWith("WindowsForms10.EDIT", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>跨进程读取控件文本（WM_GETTEXT，带超时保护避免目标窗口无响应挂起）</summary>
        private static string ReadControlText(IntPtr hwnd)
        {
            try
            {
                NativeMethods.SendMessageTimeout(hwnd, NativeMethods.WM_GETTEXTLENGTH, IntPtr.Zero, IntPtr.Zero,
                    NativeMethods.SMTO_ABORTIFHUNG, 500, out IntPtr lenPtr);
                int len = Math.Min(lenPtr.ToInt32(), MaxTextLength);
                if (len <= 0) return "";

                var sb = new StringBuilder(len + 1);
                NativeMethods.SendMessageTimeout(hwnd, NativeMethods.WM_GETTEXT, new IntPtr(len + 1), sb,
                    NativeMethods.SMTO_ABORTIFHUNG, 500, out _);
                return sb.ToString();
            }
            catch { return ""; }
        }

        /// <summary>经 UIA 读取元素文字：优先 ValuePattern，回落 TextPattern</summary>
        private static string ReadUiaText(AutomationElement element)
        {
            try
            {
                if (element.TryGetCurrentPattern(ValuePattern.Pattern, out object? valueObj)
                    && valueObj is ValuePattern valuePattern)
                {
                    string v = valuePattern.Current.Value ?? "";
                    if (v.Length > 0) return Truncate(v);
                }
            }
            catch { }

            try
            {
                if (element.TryGetCurrentPattern(TextPattern.Pattern, out object? textObj)
                    && textObj is TextPattern textPattern)
                {
                    string v = textPattern.DocumentRange.GetText(MaxTextLength) ?? "";
                    if (v.Length > 0) return v;
                }
            }
            catch { }

            return "";
        }

        /// <summary>获取窗口标题</summary>
        private static string GetWindowTitle(IntPtr hwnd)
        {
            try
            {
                var sb = new StringBuilder(256);
                NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
                return sb.ToString();
            }
            catch { return ""; }
        }

        private static string Truncate(string text)
            => text.Length <= MaxTextLength ? text : text.Substring(0, MaxTextLength);
    }
}
