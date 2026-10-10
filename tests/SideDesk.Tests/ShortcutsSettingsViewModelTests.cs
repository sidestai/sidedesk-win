using System.Collections.Generic;
using System.Windows.Input;
using SideDesk.ViewModels;
using Xunit;
using SideDesk.Services;

namespace SideDesk.Tests;

/// <summary>
/// ShortcutsSettingsViewModel（设置-快捷键页）单测（[UI-2] #72 Stage 4d 第十四批）。
/// <para>
/// 整改前这些流程分两处：<c>SettingsWindow.xaml.cs</c> 的窗口切换热键处理器与
/// <c>SettingsWindow.Voice.cs</c> 分片（热键录制、引擎、出字位置、回改上限），零测试覆盖。
/// 现在设置读写与热键服务经 <see cref="IShortcutsSeam"/> 注入替身；键盘事件由页面接收后
/// 只把（按键, 修饰键）交给 VM 判定，故录制逻辑可以脱离真实键盘测试。
/// 文本断言一律用 <c>Lang.T</c> 现算期望值。
/// </para>
/// </summary>
public class ShortcutsSettingsViewModelTests
{
    private static string T(string key) => SideDesk.Framework.Lang.T(key);

    private sealed class SpySeam : IShortcutsSeam
    {
        public bool WindowSwitch { get; set; }
        public bool VoiceInput { get; set; } = true;
        public string StartHotkey { get; set; } = "Ctrl+B";
        public string StopHotkey { get; set; } = "Ctrl+B";
        public string Engine { get; set; } = "auto";
        public string OutputMode { get; set; } = "paste";
        public int MaxRetract { get; set; } = 12;
        public List<string> Calls { get; } = new();

        public bool EnableWindowSwitchHotkey
        {
            get => WindowSwitch;
            set { Calls.Add("windowSwitch:" + value); WindowSwitch = value; }
        }

        public bool EnableVoiceInputHotkey
        {
            get => VoiceInput;
            set { Calls.Add("voiceInput:" + value); VoiceInput = value; }
        }

        public string VoiceStartHotkey
        {
            get => StartHotkey;
            set { Calls.Add("startHotkey:" + value); StartHotkey = value; }
        }

        public string VoiceStopHotkey
        {
            get => StopHotkey;
            set { Calls.Add("stopHotkey:" + value); StopHotkey = value; }
        }

        public string VoiceEngine
        {
            get => Engine;
            set { Calls.Add("engine:" + value); Engine = value; }
        }

        public string VoiceOutputMode
        {
            get => OutputMode;
            set { Calls.Add("outputMode:" + value); OutputMode = value; }
        }

        public int VoiceInjectMaxRetract
        {
            get => MaxRetract;
            set { Calls.Add("retract:" + value); MaxRetract = value; }
        }

        public void Save() => Calls.Add("save");

        public void RefreshHotkeyState() => Calls.Add("refreshHotkeys");

        public void LogOutputModeChanged(string tag) => Calls.Add("log:" + tag);
    }

    private static ShortcutsSettingsViewModel Build(SpySeam seam) => new(seam);

    [Fact]
    public void 构造_按设置填充()
    {
        var seam = new SpySeam { Engine = "whisper", OutputMode = "inject", MaxRetract = 25, VoiceInput = false, WindowSwitch = true };

        var vm = Build(seam);

        Assert.True(vm.WindowSwitchHotkeyOn);
        Assert.False(vm.VoiceInputHotkeyOn);
        Assert.False(vm.VoiceHotkeyBoxesEnabled);
        Assert.Equal("Ctrl+B", vm.StartHotkeyText);
        Assert.Equal(2, vm.VoiceEngineIndex);          // auto / sensevoice / whisper / sapi
        Assert.Equal(1, vm.VoiceOutputModeIndex);
        Assert.True(vm.InjectRetractEnabled);
        Assert.Equal("25", vm.InjectRetractText);
    }

    [Fact]
    public void 热键为空时_显示默认组合键()
    {
        var seam = new SpySeam { StartHotkey = "", StopHotkey = "   " };

        var vm = Build(seam);

        Assert.Equal("Ctrl+B", vm.StartHotkeyText);
        Assert.Equal("Ctrl+B", vm.StopHotkeyText);
    }

    [Fact]
    public void 窗口切换开关_写设置并刷新热键状态()
    {
        var seam = new SpySeam();
        var vm = Build(seam);

        vm.WindowSwitchHotkeyOn = true;

        Assert.Contains("windowSwitch:True", seam.Calls);
        Assert.Contains("save", seam.Calls);
        Assert.Contains("refreshHotkeys", seam.Calls);
    }

    [Fact]
    public void 语音开关_写设置并联动热键框可用性()
    {
        var seam = new SpySeam { VoiceInput = true };
        var vm = Build(seam);
        Assert.True(vm.VoiceHotkeyBoxesEnabled);

        vm.VoiceInputHotkeyOn = false;

        Assert.Contains("voiceInput:False", seam.Calls);
        Assert.Contains("refreshHotkeys", seam.Calls);
        Assert.False(vm.VoiceHotkeyBoxesEnabled);
    }

    [Fact]
    public void 引擎切换_写设置且同值不重复写()
    {
        var seam = new SpySeam { Engine = "auto" };
        var vm = Build(seam);

        vm.VoiceEngineIndex = 3;                       // sapi
        Assert.Contains("engine:sapi", seam.Calls);

        vm.VoiceEngineIndex = 0;                       // auto（与当前不同 → 再写一次）
        Assert.Contains("engine:auto", seam.Calls);
        int writes = seam.Calls.Count(c => c == "engine:auto");
        vm.VoiceEngineIndex = 0;                       // 同值 → 不重复
        Assert.Equal(writes, seam.Calls.Count(c => c == "engine:auto"));
    }

    [Fact]
    public void 出字位置切换_写设置记日志并联动回改框()
    {
        var seam = new SpySeam { OutputMode = "paste" };
        var vm = Build(seam);
        Assert.False(vm.InjectRetractEnabled);

        vm.VoiceOutputModeIndex = 1;                   // inject

        Assert.Contains("outputMode:inject", seam.Calls);
        Assert.Contains("log:inject", seam.Calls);
        Assert.True(vm.InjectRetractEnabled);
    }

    [Fact]
    public void 录制_单独按修饰键继续等待()
    {
        var seam = new SpySeam();
        var vm = Build(seam);

        var outcome = vm.RecordHotkey(isStart: true, Key.LeftCtrl, ModifierKeys.Control);

        Assert.Equal(HotkeyRecordOutcome.Ignore, outcome);
        Assert.DoesNotContain(seam.Calls, c => c.StartsWith("startHotkey:"));
    }

    [Fact]
    public void 录制_Esc取消()
    {
        var seam = new SpySeam();
        var vm = Build(seam);

        var outcome = vm.RecordHotkey(isStart: true, Key.Escape, ModifierKeys.Control);

        Assert.Equal(HotkeyRecordOutcome.Cancelled, outcome);
        Assert.DoesNotContain("save", seam.Calls);
    }

    [Fact]
    public void 录制_缺修饰键时提示()
    {
        var seam = new SpySeam();
        var vm = Build(seam);

        var outcome = vm.RecordHotkey(isStart: false, Key.A, ModifierKeys.None);

        Assert.Equal(HotkeyRecordOutcome.NeedModifier, outcome);
        Assert.Equal(T("settings.hotkeyModifierRequired"), vm.StopHotkeyText);
        Assert.DoesNotContain("save", seam.Calls);
    }

    [Fact]
    public void 录制_组合键分别写入开始与停止()
    {
        var seam = new SpySeam();
        var vm = Build(seam);

        var start = vm.RecordHotkey(isStart: true, Key.B, ModifierKeys.Control | ModifierKeys.Shift);
        Assert.Equal(HotkeyRecordOutcome.Accepted, start);
        Assert.Equal("Ctrl+Shift+B", vm.StartHotkeyText);
        Assert.Contains("startHotkey:Ctrl+Shift+B", seam.Calls);

        var stop = vm.RecordHotkey(isStart: false, Key.F2, ModifierKeys.Alt);
        Assert.Equal(HotkeyRecordOutcome.Accepted, stop);
        Assert.Equal("Alt+F2", vm.StopHotkeyText);
        Assert.Contains("stopHotkey:Alt+F2", seam.Calls);
        Assert.Contains("save", seam.Calls);
    }

    [Fact]
    public void 获焦提示与失焦恢复()
    {
        var seam = new SpySeam { StartHotkey = "Ctrl+J", StopHotkey = "Ctrl+K" };
        var vm = Build(seam);

        vm.BeginHotkeyRecording(isStart: true);
        Assert.Equal(T("settings.hotkeyRecording"), vm.StartHotkeyText);

        vm.EndHotkeyRecording(isStart: true);
        Assert.Equal("Ctrl+J", vm.StartHotkeyText);

        vm.EndHotkeyRecording(isStart: false);
        Assert.Equal("Ctrl+K", vm.StopHotkeyText);
    }

    [Fact]
    public void 回改上限_合法落盘非法沿用超界夹住()
    {
        var seam = new SpySeam { MaxRetract = 12 };
        var vm = Build(seam);

        vm.InjectRetractText = " 30 ";
        vm.ApplyInjectRetract();
        Assert.Contains("retract:30", seam.Calls);
        Assert.Equal("30", vm.InjectRetractText);

        vm.InjectRetractText = "abc";
        vm.ApplyInjectRetract();
        Assert.Equal("30", vm.InjectRetractText);      // 解析失败沿用已保存值
        Assert.Equal(1, seam.Calls.Count(c => c.StartsWith("retract:")));

        vm.InjectRetractText = "5000";
        vm.ApplyInjectRetract();
        Assert.Equal(ShortcutsSettingsViewModel.MaxRetractUpperBound.ToString(), vm.InjectRetractText);
    }

    [Fact]
    public void 回改上限_为零是合法值()
    {
        var seam = new SpySeam { MaxRetract = 12 };
        var vm = Build(seam);

        vm.InjectRetractText = "0";
        vm.ApplyInjectRetract();

        Assert.Contains("retract:0", seam.Calls);
        Assert.Equal("0", vm.InjectRetractText);
    }

    [Fact]
    public void 回改上限输入校验_只收数字()
    {
        Assert.True(ShortcutsSettingsViewModel.IsDigitsOnly("12"));
        Assert.False(ShortcutsSettingsViewModel.IsDigitsOnly("1a"));
        Assert.False(ShortcutsSettingsViewModel.IsDigitsOnly(""));
        Assert.False(ShortcutsSettingsViewModel.IsDigitsOnly(null));
    }

    [Fact]
    public void 再次进页面_按最新设置重读()
    {
        var seam = new SpySeam();
        var vm = Build(seam);
        seam.Engine = "sensevoice";
        seam.MaxRetract = 40;

        vm.OnPageShown();

        Assert.Equal(1, vm.VoiceEngineIndex);
        Assert.Equal("40", vm.InjectRetractText);
    }
}
