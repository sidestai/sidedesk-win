using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Windows.Threading;
using SideDesk.Services;
using SideDesk.TestKit;
using Xunit;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 语音热键**真钩子** E2E（#151 机制验证）：真实 WH_KEYBOARD_LL + 测试基建
/// KeyboardInjector 注入 Ctrl+B → 断言 VoiceStartRequested 触发 +
/// #151 取证日志（前台进程名）落盘。
///
/// <para>设置经 SettingsProvider 接缝注入（App.Current 解耦，#151）；钩子装在 STA 泵线程，
/// SendInput 从测试线程注入。注入的 Ctrl+B 被钩子吞掉（return 1）——前台应用不受影响。</para>
///
/// <para>⚠️ 真桌面瞬时侵入（钩子全局 + 注入按键 ~1s），跑在用户活桌面时有极小干扰窗口。</para>
/// </summary>
[Trait("Category", "Integration")]
[Trait("Resource", "Desktop")]
public class VoiceHotkeyHookE2ETests : IDisposable
{
    private static readonly AutoResetEvent _pumpReady = new(false);
    private static Thread? _pumpThread;
    private static Dispatcher? _pumpDispatcher;
    private static readonly string _logDir =
        Path.Combine(Path.GetTempPath(), "sd-hook-e2e-" + Guid.NewGuid().ToString("N"));

    /// <summary>钩子回调上报的按键序列（HookDiagnosticSink 收集，内存零 I/O）。</summary>
    private static readonly ConcurrentQueue<string> _seen = new();

    /// <summary>GlobalHotkeyService 已按 ADR-0025 迁组合根（#270）；集成测试宿主没有 App.OnStartup 的装配，这里登记一次</summary>
    static VoiceHotkeyHookE2ETests()
    {
        SideDesk.Composition.AppContainer.Register(() => new GlobalHotkeyService());
    }

    public VoiceHotkeyHookE2ETests()
    {
        // 固定 RuntimeLog 落盘目录（集成测试既有隔离机制）——取证断言读本目录
        Directory.CreateDirectory(_logDir);
        Framework.RuntimeLog.DirOverride = _logDir;
        _seen.Clear();
        GlobalHotkeyService.HookDiagnosticSink = m => _seen.Enqueue(m);
    }

    public void Dispose()
    {
        GlobalHotkeyService.HookDiagnosticSink = null;
        GlobalHotkeyService.SettingsProvider = null;

        // 泵线程上卸钩子 + 关派发器
        _pumpDispatcher?.Invoke(() =>
        {
            SideDesk.Composition.AppContainer.Resolve<GlobalHotkeyService>().Stop();
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        }, DispatcherPriority.Send);
        _pumpThread?.Join(3000);
        _pumpThread = null;
        _pumpReady.Reset();
    }

    [Fact]
    // Linux/Wine 上跑不了：钩子本身是通的（取证：注入后回调确实收到 vk=162 与 vk=66
    // 两个事件），卡在修饰键状态 —— Wine 在 VK_LCONTROL 按下那一刻报 ctrl=False
    // （Windows 报 True），应用的热键状态机据此认为 Ctrl 没按下，VoiceStartRequested
    // 始终不触发。
    [Trait("Category", "RequiresWindows")]
    public async Task CtrlB注入_触发VoiceStart_且取证日志落盘()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        // ---- STA 泵线程：装钩子（LL 钩子回调发生在装钩线程的消息循环上）----
        _pumpThread = new Thread(() =>
        {
            GlobalHotkeyService.SettingsProvider = () =>
                new GlobalHotkeyService.HotkeySettingsSnapshot(
                    EnableVoiceInputHotkey: true,
                    VoiceStartHotkey: "Ctrl+B",
                    VoiceStopHotkey: "Ctrl+B",
                    EnableWindowSwitchHotkey: false);
            SideDesk.Composition.AppContainer.Resolve<GlobalHotkeyService>().VoiceStartRequested += () => started.TrySetResult(true);
            SideDesk.Composition.AppContainer.Resolve<GlobalHotkeyService>().Start();
            _pumpReady.Set();
            _pumpDispatcher = Dispatcher.CurrentDispatcher;
            Dispatcher.Run();
        });
        _pumpThread.SetApartmentState(ApartmentState.STA);
        _pumpThread.IsBackground = true;
        _pumpThread.Start();
        Assert.True(_pumpReady.WaitOne(10000), "泵线程未就绪");
        Assert.True(SideDesk.Composition.AppContainer.Resolve<GlobalHotkeyService>().IsRunning, "钩子未安装");

        // ---- 测试基建注入 Ctrl+B（KeyboardInjector）----
        KeyboardInjector.SendCtrlB();

        // ---- 断言 1：VoiceStartRequested 在 5s 内触发（FireOnUI 无 App → 钩子线程直调）----
        var triggered = await Task.WhenAny(started.Task, Task.Delay(5000)) == started.Task;
        Assert.True(triggered,
            "VoiceStartRequested 未触发；回调收到的按键: [" + string.Join(" | ", _seen) + "]");

        // ---- 断言 2：#151 取证日志落盘（前台进程名）----
        var logPath = Framework.RuntimeLog.FilePath;
        var deadline = DateTime.UtcNow.AddSeconds(8);
        var found = false;
        while (DateTime.UtcNow < deadline && !found)
        {
            if (File.Exists(logPath))
            {
                var text = File.ReadAllText(logPath);
                found = text.Contains("voice start hotkey fired, foreground=");
            }
            if (!found) Thread.Sleep(300);
        }
        Assert.True(found, "取证日志未落盘（#151 插桩失效）");
    }
}
