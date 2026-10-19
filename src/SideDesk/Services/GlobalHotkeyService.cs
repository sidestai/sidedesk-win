using System;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;

namespace SideDesk.Services
{
    /// <summary>
    /// 全局快捷键服务：低级键盘钩子实现两类全局热键。
    /// 1) Ctrl+1~9 切换窗口标签（命中会吞掉按键，可能与浏览器等应用冲突，默认关闭）；
    /// 2) 语音输入热键（默认启动/停止均为 Ctrl+B，同一键切换开始/结束，组合键可在设置中修改）。
    /// 另外：语音聆听中按 ESC 取消录音（#781）——仅在录音态吞掉 ESC 并触发 <see cref="VoiceCancelRequested"/>。
    /// </summary>
    public sealed class GlobalHotkeyService
    {
        // 单例身份交由组合根（ADR-0025）：本类不再自持静态实例；构造放宽到 internal 供
        // Composition/AppBootstrap 登记，消费方经 AppContainer.Resolve 取用（#270 批次 6）

        private IntPtr _hookId = IntPtr.Zero;
        private NativeMethods.LowLevelKeyboardProc? _proc;

        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYUP = 0x0105;
        // 按键边沿过滤（#82）：按住时系统自动重复（~30Hz）不再当作按压——同键切换热键（Ctrl+B 语音启停）防抖
        private readonly KeyTransitionFilter _keyEdge = new();
        private const int VK_CONTROL = 0x11;
        private const int VK_SHIFT = 0x10;
        private const int VK_MENU = 0x12;
        private const int VK_ESCAPE = 0x1B;

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        /// <summary>钩子是否已安装</summary>
        public bool IsRunning => _hookId != IntPtr.Zero;

        /// <summary>钩子决策所需设置快照（解耦 App.Current——测试宿主无 App 也可驱动钩子，#151）。</summary>
        internal sealed record HotkeySettingsSnapshot(
            bool EnableVoiceInputHotkey, string VoiceStartHotkey, string VoiceStopHotkey, bool EnableWindowSwitchHotkey);

        /// <summary>
        /// 设置读取接缝（ADR-0003 模式）：null = 生产路径（从 App.Current 读）；
        /// 测试注入假快照即可驱动真实钩子。属性形态（ref 程序集剥字段）。
        /// </summary>
        internal static Func<HotkeySettingsSnapshot?>? SettingsProvider;

        /// <summary>
        /// 钩子诊断出口（#151）：每次 B 键按下回调时的判定快照。**内存回调，零 I/O**——
        /// LL 钩子回调内做磁盘写入会被系统摘钩（E2E 排障实证）。默认 null = 生产零开销。
        /// </summary>
        internal static Action<string>? HookDiagnosticSink;

        /// <summary>启动语音识别热键被按下（已按设置过滤，命中即被吞掉）</summary>
        public event Action? VoiceStartRequested;

        /// <summary>停止语音识别热键被按下</summary>
        public event Action? VoiceStopRequested;

        /// <summary>聆听中按下 ESC 请求取消语音会话（#781）：仅在录音态命中，命中即吞掉 ESC</summary>
        public event Action? VoiceCancelRequested;

        /// <summary>
        /// 录音态判定接缝（#781）：钩子回调在**钩子线程**调用，据此决定 ESC 是否作为「取消语音」吞掉。
        /// 实现必须线程安全且零 I/O（读 Interlocked 计量即可，禁止跨线程访问 WPF 对象）。
        /// null = 无语音会话（ESC 原样放行）。生产由 MainWindow 订阅时接到 NativeModePanel.AnyVoiceRecording。
        /// </summary>
        internal static Func<bool>? VoiceRecordingProvider;

        internal GlobalHotkeyService() { }

        /// <summary>安装全局键盘钩子（幂等）</summary>
        public void Start()
        {
            if (_hookId != IntPtr.Zero) return;

            _proc = HookCallback;
            using Process curProcess = Process.GetCurrentProcess();
            using ProcessModule curModule = curProcess.MainModule!;
            _keyEdge.Reset(); // 重装钩子清边沿状态（防陈旧按住标记，#82）
            _hookId = NativeMethods.SetWindowsHookEx(
                WH_KEYBOARD_LL, _proc,
                NativeMethods.GetModuleHandle(curModule.ModuleName), 0);
        }

        /// <summary>卸载全局键盘钩子（幂等）</summary>
        public void Stop()
        {
            if (_hookId != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_hookId);
                _hookId = IntPtr.Zero;
            }
        }

        /// <summary>按设置中各热键开关刷新钩子启停（任一功能开启即安装钩子）</summary>
        public static void RefreshState()
        {
            try
            {
                var settings = SettingsProvider?.Invoke() ?? ReadSnapshotFromApp();
                if (settings == null) return;
                if (settings.EnableWindowSwitchHotkey || settings.EnableVoiceInputHotkey)
                    Composition.AppContainer.Resolve<GlobalHotkeyService>().Start();
                else
                    Composition.AppContainer.Resolve<GlobalHotkeyService>().Stop();
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[GlobalHotkey] failed to refresh enabled state: {ex.Message}");
            }
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {

            if (nCode >= 0 && (wParam == (IntPtr)WM_KEYUP || wParam == (IntPtr)WM_SYSKEYUP))
            {
                // 抬起只维护边沿状态（#82）：漏抬会导致该键永久判为重复
                var up = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                _keyEdge.OnKeyUp(up.vkCode);
                return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
            }
            if (nCode >= 0 && (wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN))
            {
                var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);

                // 防抖核心（#82）：仅 up→down 跳变是真实按压；按住产生的自动重复判 false
                var firstDown = _keyEdge.OnKeyDown(data.vkCode);
                // 修饰键实时态（GetAsyncKeyState）提前到入口计算——诊断与判定同源（#151）
                bool ctrlDown = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
                bool altDown = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
                bool shiftDown = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
                // 入口诊断（#151）：每个 keydown 的 vk 与修饰键状态（内存零 I/O；生产 sink=null 零开销）
                HookDiagnosticSink?.Invoke($"vk={data.vkCode} first={firstDown} ctrl={ctrlDown} alt={altDown} shift={shiftDown}");
                // 设置读取走接缝（测试注入优先，生产回落 App）——#151 E2E 实证：此处残留 App 直读
                // 会让测试宿主（无 App）整个语音分支静默跳过
                var settings = SettingsProvider?.Invoke() ?? ReadSnapshotFromApp();

                // 三类热键各自抽成 Try* 方法（#781 降 HookCallback 圈复杂度，逻辑与顺序不变）：
                // 命中即返回 true，本方法吞掉按键（return 1）；全不命中则放行给下一钩子/前台应用。
                // ESC 取消语音优先于语音启停热键——录音态下 ESC 是「取消」而非普通按键。
                if (TryHandleVoiceCancelEscape(data.vkCode, firstDown, ctrlDown, altDown, shiftDown))
                    return (IntPtr)1;
                if (TryHandleVoiceHotkey(settings, data.vkCode, firstDown, ctrlDown, altDown, shiftDown))
                    return (IntPtr)1;
                if (TryHandleWindowSwitch(settings, data.vkCode, firstDown, ctrlDown))
                    return (IntPtr)1;
            }
            return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        /// <summary>
        /// ESC 取消语音聆听（#781）：仅当有语音会话正在录音、且是无修饰键的单独 ESC 首按时命中，
        /// 投递取消并返回 true（调用方吞掉按键）；非录音态返回 false 放行（ESC 在其它应用/窗口行为不受影响）。
        /// 录音态经 <see cref="VoiceRecordingProvider"/> 读 Interlocked 计量（线程安全、零 I/O），不触碰 WPF 对象。
        /// </summary>
        private bool TryHandleVoiceCancelEscape(uint vkCode, bool firstDown, bool ctrlDown, bool altDown, bool shiftDown)
        {
            if (vkCode != VK_ESCAPE || !firstDown || ctrlDown || altDown || shiftDown) return false;
            if (!(VoiceRecordingProvider?.Invoke() ?? false)) return false;
            FireOnUI(() => VoiceCancelRequested?.Invoke());
            return true;
        }

        /// <summary>
        /// 语音输入热键（#781 从 HookCallback 抽出）：停止组合更具体，优先匹配；修饰键必须完全一致
        /// （避免 Ctrl+Alt+B 同时命中 Ctrl+B）。启动/停止组合相同时视为切换键：先通知停止再通知启动，
        /// 由订阅方按录音状态决定行为。命中启停组合返回 true（吞掉按键，含按住期间的重复）。
        /// </summary>
        private bool TryHandleVoiceHotkey(HotkeySettingsSnapshot? settings, uint vkCode, bool firstDown, bool ctrlDown, bool altDown, bool shiftDown)
        {
            if (settings is not { EnableVoiceInputHotkey: true }) return false;

            // 修饰键读 GetAsyncKeyState（实时态）：LL 钩子回调里 GetKeyState 的同步态
            // 对 SendInput 注入序列不可靠（#151 E2E 实证——注入的 Ctrl 读不到）
            bool sameCombo = string.Equals(settings.VoiceStartHotkey, settings.VoiceStopHotkey, StringComparison.OrdinalIgnoreCase);
            bool stopHit = TryMatchHotkey(settings.VoiceStopHotkey, vkCode, ctrlDown, altDown, shiftDown);
            bool startHit = stopHit && sameCombo
                || TryMatchHotkey(settings.VoiceStartHotkey, vkCode, ctrlDown, altDown, shiftDown);

            // 诊断 sink（#151）：内存回调零 I/O —— LL 钩子回调内禁止磁盘写入
            //（慢回调会被系统摘钩——E2E 排障实证）。默认 null = 生产零开销。
            if (vkCode == 0x42)
                HookDiagnosticSink?.Invoke(
                    $"first={firstDown} ctrl={ctrlDown} alt={altDown} shift={shiftDown} stop={stopHit} start={startHit}");

            if (!stopHit && !startHit) return false;

            // 重复仍整体吞掉（前台应用吃不到按住期间的残余 Ctrl+B），仅首按触发（#82）
            if (firstDown)
            {
                // 取证插桩（#151）：误触发排查需要知道触发时的前台应用——
                // Ctrl+B 是浏览器/编辑器的加粗快捷键，这里按设计全局吞掉，用户感知即"没按语音键却聆听了"
                var fg = startHit ? ForegroundExeName() : null;
                if (stopHit) FireOnUI(() => VoiceStopRequested?.Invoke());
                if (startHit) FireOnUI(() =>
                {
                    // 取证写盘在派发后的 UI 线程做（不在钩子回调内——零 I/O 纪律，#151）
                    Framework.RuntimeLog.Info($"[GlobalHotkey] voice start hotkey fired, foreground={fg}");
                    VoiceStartRequested?.Invoke();
                });
            }
            return true;
        }

        /// <summary>
        /// 窗口切换热键 Ctrl+1~9（#781 从 HookCallback 抽出）：命中返回 true（吞掉按键，阻止传递给前台应用）。
        /// ctrlDown 用入口计算的实时态（见 HookCallback 顶部）。
        /// </summary>
        private bool TryHandleWindowSwitch(HotkeySettingsSnapshot? settings, uint vkCode, bool firstDown, bool ctrlDown)
        {
            if (settings is not { EnableWindowSwitchHotkey: true } || !ctrlDown) return false;
            if (!TryWindowSwitchIndex(vkCode, out int index)) return false;
            int idx = index;
            if (firstDown) // 按住 Ctrl+1~9 连发防抖（#82）
                FireOnUI(() => (Application.Current as App)?.SwitchWindowTabByHotkey(idx));
            return true;
        }

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private static HotkeySettingsSnapshot? ReadSnapshotFromApp()
            => (Application.Current as App)?.AppSettings is { } s
                ? new HotkeySettingsSnapshot(s.EnableVoiceInputHotkey, s.VoiceStartHotkey,
                    s.VoiceStopHotkey, s.EnableWindowSwitchHotkey)
                : null;

        /// <summary>事件统一投递到 UI 线程：无 WPF Application（测试宿主）时**同步直调**——
        /// 生产行为不变（BeginInvoke 回 UI 线程），测试里事件在钩子线程即时可达（#151）。
        ///
        /// <para>投递走 <see cref="Framework.UiDispatch.Post"/>（#340 的调度单一入口），不再直写
        /// <c>Application.Current.Dispatcher.BeginInvoke</c>：后者在「<c>Application.Current</c> 非 null
        /// 但其宿主线程已退出」时会**静默吞掉**回调（#740 根因），UiDispatch 有死调度器兜底。</para></summary>
        private static void FireOnUI(Action action) => Framework.UiDispatch.Post(action);

        /// <summary>前台窗口的进程名（取证用；异常时返回 "?"——取证失败不影响热键本身）。</summary>
        private static string ForegroundExeName()
        {
            try
            {
                var fg = NativeMethods.GetForegroundWindow();
                if (fg == IntPtr.Zero) return "?";
                _ = NativeMethods.GetWindowThreadProcessId(fg, out var pid);
                return Process.GetProcessById((int)pid).ProcessName;
            }
            catch { return "?"; }
        }

        /// <summary>
        /// 窗口切换热键的**键位映射单一实现**（#472）：主键盘 1~9（0x31-0x39）与小键盘 1~9
        /// （0x61-0x69）→ 0 基下标。全局钩子（本类）与窗口级处理器（MainWindow.PreviewKeyDown）
        /// 共用此映射——消除两处各自解析键位的双实现。
        /// </summary>
        public static bool TryWindowSwitchIndex(uint vkCode, out int index)
        {
            if (vkCode >= 0x31 && vkCode <= 0x39) { index = (int)(vkCode - 0x31); return true; }
            if (vkCode >= 0x61 && vkCode <= 0x69) { index = (int)(vkCode - 0x61); return true; }
            index = -1;
            return false;
        }

        /// <summary>
        /// 匹配形如 "Ctrl+Alt+B" 的热键字符串：修饰键状态必须与组合完全一致，主键虚拟键码一致。
        /// 主键支持字母（A~Z）、数字（0~9）与 F1~F12。
        /// </summary>
        private static bool TryMatchHotkey(string? combo, uint vkCode, bool ctrlDown, bool altDown, bool shiftDown)
        {
            if (string.IsNullOrWhiteSpace(combo)) return false;
            bool needCtrl = false, needAlt = false, needShift = false;
            string? main = null;

            foreach (string part in combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string p = part.Trim().ToLowerInvariant();
                switch (p)
                {
                    case "ctrl": case "control": needCtrl = true; break;
                    case "alt": needAlt = true; break;
                    case "shift": needShift = true; break;
                    default: main = part.Trim(); break;
                }
            }

            if (main == null) return false;
            if (needCtrl != ctrlDown || needAlt != altDown || needShift != shiftDown) return false;

            uint targetVk;
            if (main.Length == 1)
            {
                char c = char.ToUpperInvariant(main[0]);
                if (c >= 'A' && c <= 'Z') targetVk = (uint)c;
                else if (c >= '0' && c <= '9') targetVk = (uint)c;
                else return false;
            }
            else if (main.StartsWith("F", StringComparison.OrdinalIgnoreCase)
                     && int.TryParse(main.AsSpan(1), out int fn) && fn >= 1 && fn <= 12)
            {
                targetVk = 0x70u + (uint)(fn - 1); // F1~F12
            }
            else return false;

            return vkCode == targetVk;
        }
    }
}
