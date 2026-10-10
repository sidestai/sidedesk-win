using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using SideDesk.Framework;
using SideDesk.Services;

namespace SideDesk.ViewModels;

/// <summary>热键录制框按下一个键后的处理结果（页面据此决定是否继续等待 / 移走焦点）</summary>
public enum HotkeyRecordOutcome
{
    /// <summary>仍是修饰键：继续等待主键（吞掉按键，不移焦）</summary>
    Ignore,

    /// <summary>按了 Esc：取消录制并移焦</summary>
    Cancelled,

    /// <summary>没有修饰键：提示需要 Ctrl/Alt（吞掉按键，不移焦）</summary>
    NeedModifier,

    /// <summary>已记录新组合键并落盘，移焦</summary>
    Accepted,
}

/// <summary>
/// 设置-快捷键页（[UI-2] #72 Stage 4d 第十四批）：Ctrl + 数字 切换窗口、
/// 语音输入快捷键（开始 / 停止键录制、识别引擎、出字位置、回改上限）。
/// <para>
/// 整改前这些控件由两处维护：<c>SettingsWindow.xaml.cs</c> 的 <c>WindowSwitchHotkeySwitch_Changed</c>
/// 与整个 <c>SettingsWindow.Voice.cs</c> 分片（热键录制、引擎选择、出字位置与回改上限，约 180 行），
/// 初值由跨全页的 <c>LoadCurrentSettings()</c> 调用 <c>LoadVoiceSettings()</c> 填充，零测试覆盖。
/// 现在：设置读写与热键服务经 <see cref="IShortcutsSeam"/> 注入替身；键盘事件仍由页面 code-behind 接收，
/// 但「怎么解释这次按键」的判定（修饰键等待 / Esc 取消 / 缺修饰键提示 / 记录组合键）全在 VM 内，
/// 页面只按结果设置 Handled 与移走焦点。
/// </para>
/// </summary>
public sealed class ShortcutsSettingsViewModel : ViewModelBase
{
    /// <summary>单次回改退格数的合法上界（再多就不是「改口」而是「删用户内容」了）</summary>
    public const int MaxRetractUpperBound = 200;

    /// <summary>热键为空时的显示默认值（与整改前一致）</summary>
    private const string DefaultHotkey = "Ctrl+B";

    /// <summary>识别引擎下拉的取值（与整改前的 ComboBoxItem Tag 一致）</summary>
    private static readonly string[] EngineTags = { "auto", "sensevoice", "whisper", "sapi" };

    /// <summary>出字位置下拉的取值</summary>
    private static readonly string[] OutputModeTags = { "paste", "inject" };

    private readonly IShortcutsSeam _seam;

    public ShortcutsSettingsViewModel(IShortcutsSeam? seam = null)
    {
        _seam = seam ?? new ShortcutsSeam();

        EngineOptions.Add(new OptionItem(Lang.T("settings.voiceEngineAuto"), "auto"));
        EngineOptions.Add(new OptionItem(Lang.T("settings.voiceEngineSenseVoice"), "sensevoice"));
        EngineOptions.Add(new OptionItem(Lang.T("settings.voiceEngineWhisper"), "whisper"));
        EngineOptions.Add(new OptionItem(Lang.T("settings.voiceEngineSapi"), "sapi"));

        OutputModeOptions.Add(new OptionItem(Lang.T("settings.voiceOutputPaste"), "paste"));
        OutputModeOptions.Add(new OptionItem(Lang.T("settings.voiceOutputInject"), "inject"));

        Load();
    }

    private bool _suppress;

    // ==================== Ctrl + 数字 切换窗口 ====================

    private bool _windowSwitchHotkeyOn;
    /// <summary>Ctrl + 数字 切换窗口</summary>
    public bool WindowSwitchHotkeyOn
    {
        get => _windowSwitchHotkeyOn;
        set
        {
            if (!SetProperty(ref _windowSwitchHotkeyOn, value) || _suppress) return;
            _seam.EnableWindowSwitchHotkey = value;
            _seam.Save();
            _seam.RefreshHotkeyState();
        }
    }

    // ==================== 语音输入快捷键 ====================

    private bool _voiceInputHotkeyOn;
    /// <summary>语音输入快捷键总开关</summary>
    public bool VoiceInputHotkeyOn
    {
        get => _voiceInputHotkeyOn;
        set
        {
            if (!SetProperty(ref _voiceInputHotkeyOn, value) || _suppress) return;
            _seam.EnableVoiceInputHotkey = value;
            _seam.Save();
            _seam.RefreshHotkeyState();
            OnPropertyChanged(nameof(VoiceHotkeyBoxesEnabled));
        }
    }

    /// <summary>两个热键框可用（仅在总开关打开时可编辑）</summary>
    public bool VoiceHotkeyBoxesEnabled => VoiceInputHotkeyOn;

    private string _startHotkeyText = DefaultHotkey;
    /// <summary>开始识别热键文本</summary>
    public string StartHotkeyText
    {
        get => _startHotkeyText;
        private set => SetProperty(ref _startHotkeyText, value);
    }

    private string _stopHotkeyText = DefaultHotkey;
    /// <summary>停止识别热键文本</summary>
    public string StopHotkeyText
    {
        get => _stopHotkeyText;
        private set => SetProperty(ref _stopHotkeyText, value);
    }

    /// <summary>识别引擎下拉项（自动 / SenseVoice / Whisper / SAPI）</summary>
    public ObservableCollection<OptionItem> EngineOptions { get; } = new();

    private int _voiceEngineIndex;
    /// <summary>识别引擎下拉索引（写设置，下次侧栏窗口重建 / 应用重启后由工厂生效）</summary>
    public int VoiceEngineIndex
    {
        get => _voiceEngineIndex;
        set
        {
            if (!SetProperty(ref _voiceEngineIndex, value) || _suppress) return;
            if (value < 0 || value >= EngineOptions.Count) return;
            string tag = EngineOptions[value].Tag;
            if (_seam.VoiceEngine == tag) return;
            _seam.VoiceEngine = tag;
            _seam.Save();
        }
    }

    /// <summary>出字位置下拉项（粘贴到焦点 / 模拟键入）</summary>
    public ObservableCollection<OptionItem> OutputModeOptions { get; } = new();

    private int _voiceOutputModeIndex;
    /// <summary>出字位置下拉索引（写设置，下一轮语音会话生效）</summary>
    public int VoiceOutputModeIndex
    {
        get => _voiceOutputModeIndex;
        set
        {
            if (!SetProperty(ref _voiceOutputModeIndex, value) || _suppress) return;
            if (value < 0 || value >= OutputModeOptions.Count) return;
            string tag = OutputModeOptions[value].Tag;
            OnPropertyChanged(nameof(InjectRetractEnabled));
            if (_seam.VoiceOutputMode == tag) return;
            _seam.VoiceOutputMode = tag;
            _seam.Save();
            _seam.LogOutputModeChanged(tag);
        }
    }

    /// <summary>回改上限输入框可用（只在 inject 档有意义：paste 档置灰，避免用户改了却看不到效果）</summary>
    public bool InjectRetractEnabled => VoiceOutputModeIndex == 1;

    private string _injectRetractText = "12";
    /// <summary>回改上限文本（失焦提交）</summary>
    public string InjectRetractText
    {
        get => _injectRetractText;
        set => SetProperty(ref _injectRetractText, value);
    }

    // ==================== 加载 ====================

    /// <summary>切换到本页时调用：按当前设置重读各控件</summary>
    public void OnPageShown() => Load();

    /// <summary>读取设置填充控件（等价于整改前 LoadVoiceSettings + 窗口切换热键行）</summary>
    public void Load()
    {
        _suppress = true;
        try
        {
            WindowSwitchHotkeyOn = _seam.EnableWindowSwitchHotkey;
            VoiceInputHotkeyOn = _seam.EnableVoiceInputHotkey;
            StartHotkeyText = string.IsNullOrWhiteSpace(_seam.VoiceStartHotkey) ? DefaultHotkey : _seam.VoiceStartHotkey;
            StopHotkeyText = string.IsNullOrWhiteSpace(_seam.VoiceStopHotkey) ? DefaultHotkey : _seam.VoiceStopHotkey;

            string engine = (_seam.VoiceEngine ?? "auto").Trim().ToLowerInvariant();
            VoiceEngineIndex = engine switch { "sensevoice" => 1, "whisper" => 2, "sapi" => 3, _ => 0 };

            string mode = (_seam.VoiceOutputMode ?? "paste").Trim().ToLowerInvariant();
            VoiceOutputModeIndex = mode == "inject" ? 1 : 0;

            int retract = Math.Clamp(_seam.VoiceInjectMaxRetract, 0, MaxRetractUpperBound);
            InjectRetractText = retract.ToString(CultureInfo.InvariantCulture);
        }
        finally
        {
            _suppress = false;
        }
    }

    // ==================== 热键录制（由页面 code-behind 的事件转发调用） ====================

    /// <summary>热键录制框获焦：提示按下新组合键</summary>
    public void BeginHotkeyRecording(bool isStart) => SetHotkeyText(isStart, Lang.T("settings.hotkeyRecording"));

    /// <summary>未录入新组合键就失焦：恢复原值</summary>
    public void EndHotkeyRecording(bool isStart) => SetHotkeyText(isStart, CurrentHotkey(isStart));

    /// <summary>
    /// 录制组合键：按下非修饰键时与当前修饰键组合作为新热键（必须含 Ctrl/Alt/Shift，避免误录普通字母）。
    /// 页面收到 <see cref="HotkeyRecordOutcome.Cancelled"/> 或 <see cref="HotkeyRecordOutcome.Accepted"/> 时移走焦点。
    /// </summary>
    public HotkeyRecordOutcome RecordHotkey(bool isStart, System.Windows.Input.Key key,
        System.Windows.Input.ModifierKeys modifiers)
    {
        // 单独按下修饰键时继续等待主键；其他功能键同理（都吞掉按键但不移焦）
        if (key is System.Windows.Input.Key.LeftCtrl or System.Windows.Input.Key.RightCtrl
                or System.Windows.Input.Key.LeftAlt or System.Windows.Input.Key.RightAlt
                or System.Windows.Input.Key.LeftShift or System.Windows.Input.Key.RightShift)
            return HotkeyRecordOutcome.Ignore;

        if (key == System.Windows.Input.Key.Escape)
            return HotkeyRecordOutcome.Cancelled;

        if (modifiers == System.Windows.Input.ModifierKeys.None)
        {
            SetHotkeyText(isStart, Lang.T("settings.hotkeyModifierRequired"));
            return HotkeyRecordOutcome.NeedModifier;
        }

        var sb = new StringBuilder();
        if (modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control)) sb.Append("Ctrl+");
        if (modifiers.HasFlag(System.Windows.Input.ModifierKeys.Alt)) sb.Append("Alt+");
        if (modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift)) sb.Append("Shift+");
        sb.Append(key.ToString());
        string combo = sb.ToString();

        if (isStart) _seam.VoiceStartHotkey = combo;
        else _seam.VoiceStopHotkey = combo;
        SetHotkeyText(isStart, combo);
        _seam.Save();
        return HotkeyRecordOutcome.Accepted;
    }

    private string CurrentHotkey(bool isStart)
    {
        string value = isStart ? _seam.VoiceStartHotkey : _seam.VoiceStopHotkey;
        return string.IsNullOrWhiteSpace(value) ? DefaultHotkey : value;
    }

    private void SetHotkeyText(bool isStart, string text)
    {
        if (isStart) StartHotkeyText = text;
        else StopHotkeyText = text;
    }

    // ==================== 回改上限 ====================

    /// <summary>回改上限输入框：只收数字（其余按键直接吞掉，免得等到失焦才报错）</summary>
    public static bool IsDigitsOnly(string? text) => !string.IsNullOrEmpty(text) && Regex.IsMatch(text, "^[0-9]+$");

    /// <summary>失焦时落盘：空 / 非法沿用当前值，超上界夹到 200（不弹错误框，直接纠正）</summary>
    public void ApplyInjectRetract()
    {
        if (_suppress) return;
        int value = _seam.VoiceInjectMaxRetract;   // 解析失败沿用已保存的值，不引入第二个默认值来源
        if (int.TryParse(InjectRetractText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
            value = parsed;
        value = Math.Clamp(value, 0, MaxRetractUpperBound);
        InjectRetractText = value.ToString(CultureInfo.InvariantCulture);

        if (_seam.VoiceInjectMaxRetract == value) return;
        _seam.VoiceInjectMaxRetract = value;
        _seam.Save();
    }
}
