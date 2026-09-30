using System.Windows;

namespace SideDesk
{
    /// <summary>
    /// 数据看板连接方式选择对话框：添加数据卡片后首次弹出，
    /// 让用户选择浏览器插件模式（默认，自动安装）或 CDP 连接模式。
    /// </summary>
    public partial class DataConnectionModeDialog : Window
    {
        /// <summary>用户选择的连接方式："extension" 或 "cdp"</summary>
        public string SelectedMode { get; private set; } = "extension";

        public DataConnectionModeDialog()
        {
            InitializeComponent();
            SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(this, App.IsCurrentThemeLight());
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            SelectedMode = rbCdp.IsChecked == true ? "cdp" : "extension";
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
