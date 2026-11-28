using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// 设置-快捷键页（[UI-2] #72 Stage 4d 第十四批）：状态与流程在
/// <see cref="ShortcutsSettingsViewModel"/>，本文件只做键盘事件的接线——
/// 热键录制框的获焦 / 失焦 / 按键（判定在 VM，本文件只按结果吞键与移焦），
/// 以及回改上限框的「只收数字」与失焦提交。
/// </summary>
public partial class ShortcutsSettingsPage : UserControl
{
    private readonly ShortcutsSettingsViewModel _viewModel;

    public ShortcutsSettingsPage()
    {
        InitializeComponent();
        _viewModel = new ShortcutsSettingsViewModel();
        DataContext = _viewModel;
    }

    /// <summary>供宿主设置窗口调用（导航到本页时重读设置）</summary>
    public ShortcutsSettingsViewModel ViewModel => _viewModel;

    /// <summary>事件来源是否为「开始识别」热键框</summary>
    private bool IsStart(object sender) => ReferenceEquals(sender, StartHotkeyBox);

    /// <summary>热键录制框获焦：提示按下新组合键</summary>
    private void VoiceHotkeyBox_GotFocus(object sender, RoutedEventArgs e)
        => _viewModel.BeginHotkeyRecording(IsStart(sender));

    /// <summary>未录入新组合键就失焦：恢复原值</summary>
    private void VoiceHotkeyBox_LostFocus(object sender, RoutedEventArgs e)
        => _viewModel.EndHotkeyRecording(IsStart(sender));

    /// <summary>录制组合键：判定在 VM，本文件按结果吞键并在需要时移走焦点</summary>
    private void VoiceHotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var outcome = _viewModel.RecordHotkey(IsStart(sender), key, Keyboard.Modifiers);
        if (outcome is HotkeyRecordOutcome.Cancelled or HotkeyRecordOutcome.Accepted)
            ((UIElement)sender).MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
    }

    /// <summary>回改上限框：只收数字（其余按键直接吞掉，免得等到失焦才报错）</summary>
    private void InjectRetractBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
        => e.Handled = !ShortcutsSettingsViewModel.IsDigitsOnly(e.Text);

    /// <summary>回改上限框失焦提交</summary>
    private void InjectRetractBox_LostFocus(object sender, RoutedEventArgs e) => _viewModel.ApplyInjectRetract();
}
