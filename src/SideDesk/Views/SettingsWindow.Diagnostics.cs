using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Framework;
using SideDesk.Services;

namespace SideDesk
{
    /// <summary>
    /// 设置页的诊断分片（issue #5）：把日志从「藏在 %LocalAppData%\SideDesk\Logs」变成设置页可用的出口。
    /// <list type="bullet">
    /// <item>打开日志目录 / 导出诊断包（日志 + 版本 + 环境 + 插件清单，实现在 <see cref="DiagnosticsService"/>）；</item>
    /// <item>日志级别（写 <c>Settings.LogLevel</c> 并立即 <see cref="RuntimeLog.ApplyConfig"/>，无需重启）；</item>
    /// <item>keyboard.log 隐私闸门（联动既有 <c>Settings.KeyboardLogEnabled</c>，由 KeyboardHookService 消费）。</item>
    /// </list>
    /// 拆到独立 partial 而非塞进主文件：check-ui-decoupling.ps1 的「巨类只减不增」红线要求新增接线先让主文件变短。
    /// </summary>
    public partial class SettingsWindow
    {
        /// <summary>加载诊断区状态（由设置页统一加载流程调用）</summary>
        private void LoadDiagnosticsSettings()
        {
            var level = (RuntimeLog.ParseLevel(_app.AppSettings.LogLevel)).ToString();
            foreach (var item in logLevelCombo.Items)
            {
                if (item is ComboBoxItem ci && string.Equals(ci.Tag?.ToString(), level, StringComparison.OrdinalIgnoreCase))
                {
                    logLevelCombo.SelectedItem = ci;
                    break;
                }
            }
            if (logLevelCombo.SelectedIndex < 0) logLevelCombo.SelectedIndex = 1;   // 未知值回落 Info（ParseLevel 的同一口径）

            keyboardLogSwitch.IsChecked = _app.AppSettings.KeyboardLogEnabled;
        }

        /// <summary>日志级别下拉：落盘 + 立即生效（环境变量 SIDESK_LOG_LEVEL 优先时以环境变量为准，如实回显）</summary>
        private void LogLevelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading) return;
            if (logLevelCombo.SelectedItem is not ComboBoxItem item) return;
            var tag = item.Tag as string ?? "Info";
            if (!string.Equals(_app.AppSettings.LogLevel, tag, StringComparison.Ordinal))
            {
                _app.AppSettings.LogLevel = tag;
                _app.AppSettings.Save();
            }
            RuntimeLog.ApplyConfig(tag);   // 环境变量优先；这里只负责把「实际生效级别」如实告知用户
            diagnosticsStatusText.Text = Lang.TF("settings.diagnosticsLogLevelApplied", RuntimeLog.MinLevel.ToString());
        }

        /// <summary>键盘事件日志开关：只写设置，由 KeyboardHookService 每次落盘前读取（无需重启）</summary>
        private void KeyboardLogSwitch_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoading) return;
            bool on = keyboardLogSwitch.IsChecked == true;
            if (_app.AppSettings.KeyboardLogEnabled == on) return;
            _app.AppSettings.KeyboardLogEnabled = on;
            _app.AppSettings.Save();
            RuntimeLog.Info("Diagnostics", $"键盘事件日志（keyboard.log）已{(on ? "开启" : "关闭")}");
        }

        /// <summary>打开日志目录（目录不存在则先建，避免点了没反应）</summary>
        private void OpenLogFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                DiagnosticsService.OpenLogDirectory();
            }
            catch (Exception ex)
            {
                RuntimeLog.Error("Diagnostics", ex);
                diagnosticsStatusText.Text = Lang.TF("settings.diagnosticsExportFailed", ex.Message);
            }
        }

        /// <summary>导出诊断包：IO 放后台线程，按钮期间禁用防重复导出</summary>
        private async void ExportDiagnostics_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button) return;
            button.IsEnabled = false;
            diagnosticsStatusText.Text = "";
            try
            {
                var path = await Task.Run(() => DiagnosticsService.CreateBundle()).ConfigureAwait(true);
                diagnosticsStatusText.Text = Lang.TF("settings.diagnosticsExported", path);
            }
            catch (Exception ex)
            {
                RuntimeLog.Error("Diagnostics", ex);
                diagnosticsStatusText.Text = Lang.TF("settings.diagnosticsExportFailed", ex.Message);
            }
            finally
            {
                button.IsEnabled = true;
            }
        }
    }
}
