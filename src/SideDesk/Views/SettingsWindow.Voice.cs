using System;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SideDesk
{
    /// <summary>
    /// 设置页的语音分片。两块内容：
    /// <list type="number">
    /// <item><b>出字位置</b>（ADR-0014 新增）：paste/inject 两档与回改上限。两项都**立即生效**
    /// （下一轮语音会话读取），无需重启——出字位置在 <c>MainWindow.BeginVoiceInjectionIfNeeded</c>
    /// 每次会话开始时读取。</item>
    /// <item><b>语音热键与引擎选择</b>：自 SettingsWindow.xaml.cs **原样搬来**（纯搬家，零行为变化）。
    /// 搬的理由是 check-ui-decoupling.ps1 的「巨类只减不增」红线——加一行设置接线就得先让主文件变短。</item>
    /// </list>
    /// </summary>
    public partial class SettingsWindow
    {
        /// <summary>单次回改退格数的合法上界（再多就不是"改口"而是"删用户内容"了）</summary>
        private const int MaxRetractUpperBound = 200;

        /// <summary>
        /// 加载语音设置（由设置页统一加载流程调用）：热键与引擎选择、出字位置与回改上限。
        /// 热键/引擎这几行原在主文件的 <c>LoadSettings</c> 里——同域归位到本分片：
        /// 主文件的初始化段落更内聚，同时给「巨类只减不增」（check-ui-decoupling.ps1）腾出净减空间。
        /// </summary>
        private void LoadVoiceSettings()
        {
            voiceInputHotkeySwitch.IsChecked = _app.AppSettings.EnableVoiceInputHotkey;
            voiceStartHotkeyBox.Text = string.IsNullOrWhiteSpace(_app.AppSettings.VoiceStartHotkey) ? "Ctrl+B" : _app.AppSettings.VoiceStartHotkey;
            voiceStopHotkeyBox.Text = string.IsNullOrWhiteSpace(_app.AppSettings.VoiceStopHotkey) ? "Ctrl+B" : _app.AppSettings.VoiceStopHotkey;
            // 识别引擎选择（issue #44）：按 Tag 匹配设置值（auto/whisper/sapi），未知值回落 auto
            var engineTag = (_app.AppSettings.VoiceEngine ?? "auto").Trim().ToLowerInvariant();
            voiceEngineCombo.SelectedIndex = engineTag switch { "sensevoice" => 1, "whisper" => 2, "sapi" => 3, _ => 0 };
            UpdateVoiceHotkeyUIEnabled();

            var mode = (_app.AppSettings.VoiceOutputMode ?? "paste").Trim().ToLowerInvariant();
            voiceOutputModeCombo.SelectedIndex = mode == "inject" ? 1 : 0;

            int retract = Math.Clamp(_app.AppSettings.VoiceInjectMaxRetract, 0, MaxRetractUpperBound);
            voiceInjectMaxRetractBox.Text = retract.ToString(CultureInfo.InvariantCulture);

            UpdateVoiceInjectControlsEnabled();
        }

        /// <summary>出字位置下拉：写设置（下一轮语音会话生效）</summary>
        private void VoiceOutputModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading) return;
            if (voiceOutputModeCombo?.SelectedItem is not ComboBoxItem item) return;
            var tag = item.Tag as string ?? "paste";
            UpdateVoiceInjectControlsEnabled();
            if (_app.AppSettings.VoiceOutputMode == tag) return;
            _app.AppSettings.VoiceOutputMode = tag;
            _app.AppSettings.Save();
            Framework.RuntimeLog.Info("Voice", $"语音出字位置切为 {tag}（下一轮语音会话生效）");
        }

        /// <summary>回改上限只在 inject 档有意义：paste 档置灰，避免用户改了却看不到任何效果</summary>
        private void UpdateVoiceInjectControlsEnabled()
        {
            bool inject = (voiceOutputModeCombo?.SelectedIndex ?? 0) == 1;
            if (voiceInjectMaxRetractBox != null) voiceInjectMaxRetractBox.IsEnabled = inject;
        }

        /// <summary>回改上限输入框：只收数字（其余按键直接吞掉，免得等到失焦才报错）</summary>
        private void VoiceInjectMaxRetractBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
            => e.Handled = !Regex.IsMatch(e.Text, "^[0-9]+$");

        /// <summary>失焦时落盘：空/非法沿用当前值，超上界夹到 200（不弹错误框，直接纠正）</summary>
        private void VoiceInjectMaxRetractBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            int value = _app.AppSettings.VoiceInjectMaxRetract;   // 解析失败沿用已保存的值，不引入第二个默认值来源
            if (int.TryParse(voiceInjectMaxRetractBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                value = parsed;
            value = Math.Clamp(value, 0, MaxRetractUpperBound);
            voiceInjectMaxRetractBox.Text = value.ToString(CultureInfo.InvariantCulture);

            if (_app.AppSettings.VoiceInjectMaxRetract == value) return;
            _app.AppSettings.VoiceInjectMaxRetract = value;
            _app.AppSettings.Save();
        }

        // ═══════════ 语音输入快捷键 ═══════════

        /// <summary>识别引擎下拉：写设置（下次侧栏窗口重建/应用重启后由工厂生效——issue #44）</summary>
        private void VoiceEngineCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (voiceEngineCombo?.SelectedItem is not System.Windows.Controls.ComboBoxItem item) return;
            var tag = item.Tag as string ?? "auto";
            if (_app.AppSettings.VoiceEngine == tag) return;
            _app.AppSettings.VoiceEngine = tag;
            _app.AppSettings.Save();
        }

        private void VoiceInputHotkeySwitch_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            _app.AppSettings.EnableVoiceInputHotkey = voiceInputHotkeySwitch.IsChecked == true;
            _app.AppSettings.Save();

            Services.GlobalHotkeyService.RefreshState();
            UpdateVoiceHotkeyUIEnabled();
        }

        private void UpdateVoiceHotkeyUIEnabled()
        {
            bool enabled = voiceInputHotkeySwitch.IsChecked == true;
            voiceStartHotkeyBox.IsEnabled = enabled;
            voiceStopHotkeyBox.IsEnabled = enabled;
        }

        /// <summary>热键录制框获焦：提示按下新组合键</summary>
        private void VoiceHotkeyBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox box) box.Text = Framework.Lang.T("settings.hotkeyRecording");
        }

        /// <summary>未录入新组合键就失焦：恢复原值</summary>
        private void VoiceHotkeyBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is not TextBox box) return;
            box.Text = box == voiceStartHotkeyBox
                ? (_app.AppSettings.VoiceStartHotkey ?? "Ctrl+B")
                : (_app.AppSettings.VoiceStopHotkey ?? "Ctrl+B");
        }

        /// <summary>录制组合键：按下非修饰键时与当前修饰键组合作为新热键（必须含 Ctrl/Alt，避免误录普通字母）</summary>
        private void VoiceHotkeyBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (sender is not TextBox box) return;
            e.Handled = true;

            var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
            // 单独按下修饰键时继续等待主键；Esc 取消录制；其他非字母数字功能键忽略（继续等待）
            if (key is System.Windows.Input.Key.LeftCtrl or System.Windows.Input.Key.RightCtrl
                    or System.Windows.Input.Key.LeftAlt or System.Windows.Input.Key.RightAlt
                    or System.Windows.Input.Key.LeftShift or System.Windows.Input.Key.RightShift)
                return;
            if (key == System.Windows.Input.Key.Escape)
            {
                box.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.Next));
                return;
            }

            var modifiers = System.Windows.Input.Keyboard.Modifiers;
            if (modifiers == System.Windows.Input.ModifierKeys.None)
            {
                box.Text = Framework.Lang.T("settings.hotkeyModifierRequired");
                return;
            }

            var sb = new System.Text.StringBuilder();
            if (modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control)) sb.Append("Ctrl+");
            if (modifiers.HasFlag(System.Windows.Input.ModifierKeys.Alt)) sb.Append("Alt+");
            if (modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift)) sb.Append("Shift+");
            sb.Append(key.ToString());
            string combo = sb.ToString();

            if (box == voiceStartHotkeyBox)
            {
                _app.AppSettings.VoiceStartHotkey = combo;
                voiceStartHotkeyBox.Text = combo;
            }
            else
            {
                _app.AppSettings.VoiceStopHotkey = combo;
                voiceStopHotkeyBox.Text = combo;
            }
            _app.AppSettings.Save();
            box.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.Next));
        }
    }
}
