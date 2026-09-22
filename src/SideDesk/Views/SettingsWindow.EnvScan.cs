using System.Windows;

namespace SideDesk;

// 设置-开发者页-AI 环境体检（#61）：入口仅打开窗口，扫描逻辑见 Services/EnvScanService。
// 独立 partial 遵守红线 #8（不膨胀 SettingsWindow 主文件）。
public partial class SettingsWindow
{
    private void EnvScanOpen_Click(object sender, RoutedEventArgs e)
    {
        var win = new Views.EnvScanWindow { Owner = this };
        win.Show();
    }
}
