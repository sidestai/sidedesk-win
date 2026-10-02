using SideDesk.Framework;

namespace SideDesk.ViewModels;

/// <summary>
/// 快捷键页（设置-快捷键）的宿主能力（默认实现读写 AppSettings 并联动全局热键服务；单测注入替身）。
/// <para>
/// 整改前这些调用直接写在 <c>SettingsWindow.xaml.cs</c> 的 <c>WindowSwitchHotkeySwitch_Changed</c> 与
/// <c>SettingsWindow.Voice.cs</c> 分片里（热键录制、引擎/出字位置、回改上限）。
/// 整改后该分片整体迁出，宿主不再保留语音逻辑。
/// </para>
/// </summary>
public interface IShortcutsSeam
{
    /// <summary>Ctrl + 数字 切换窗口</summary>
    bool EnableWindowSwitchHotkey { get; set; }

    /// <summary>语音输入快捷键总开关</summary>
    bool EnableVoiceInputHotkey { get; set; }

    /// <summary>语音开始键（形如 Ctrl+B）</summary>
    string VoiceStartHotkey { get; set; }

    /// <summary>语音停止键（形如 Ctrl+B）</summary>
    string VoiceStopHotkey { get; set; }

    /// <summary>语音识别引擎："auto" / "sensevoice" / "whisper" / "sapi"</summary>
    string VoiceEngine { get; set; }

    /// <summary>语音出字位置："paste" / "inject"</summary>
    string VoiceOutputMode { get; set; }

    /// <summary>inject 档的单次回改退格数上限</summary>
    int VoiceInjectMaxRetract { get; set; }

    /// <summary>落盘当前设置</summary>
    void Save();

    /// <summary>按各热键开关刷新全局键盘钩子启停（任一功能开启即安装）</summary>
    void RefreshHotkeyState();

    /// <summary>记录出字位置切换（供运行日志回溯）</summary>
    void LogOutputModeChanged(string tag);
}

/// <summary>seam 的真实实现：AppSettings + GlobalHotkeyService 直通。</summary>
internal sealed class ShortcutsSeam : IShortcutsSeam
{
    private static App? Host => System.Windows.Application.Current as App;

    private static SideDesk.Settings S => Host!.AppSettings;

    public bool EnableWindowSwitchHotkey
    {
        get => S.EnableWindowSwitchHotkey;
        set => S.EnableWindowSwitchHotkey = value;
    }

    public bool EnableVoiceInputHotkey
    {
        get => S.EnableVoiceInputHotkey;
        set => S.EnableVoiceInputHotkey = value;
    }

    public string VoiceStartHotkey
    {
        get => S.VoiceStartHotkey;
        set => S.VoiceStartHotkey = value;
    }

    public string VoiceStopHotkey
    {
        get => S.VoiceStopHotkey;
        set => S.VoiceStopHotkey = value;
    }

    public string VoiceEngine
    {
        get => S.VoiceEngine;
        set => S.VoiceEngine = value;
    }

    public string VoiceOutputMode
    {
        get => S.VoiceOutputMode;
        set => S.VoiceOutputMode = value;
    }

    public int VoiceInjectMaxRetract
    {
        get => S.VoiceInjectMaxRetract;
        set => S.VoiceInjectMaxRetract = value;
    }

    public void Save() => S.Save();

    public void RefreshHotkeyState() => Services.GlobalHotkeyService.RefreshState();

    public void LogOutputModeChanged(string tag)
        => RuntimeLog.Info("Voice", $"语音出字位置切为 {tag}（下一轮语音会话生效）");
}
