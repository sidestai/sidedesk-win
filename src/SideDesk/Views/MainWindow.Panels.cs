using System.Windows;

namespace SideDesk
{
    /// <summary>
    /// 主窗口面板刷新辅助（partial 拆分，避免 MainWindow.xaml.cs 膨胀）。
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>重渲染所有主窗口的原生面板（供设置页/市场页等调用）。</summary>
        public static void RefreshAllNativePanels()
        {
            foreach (Window window in Application.Current.Windows)
                if (window is MainWindow mw) mw.RefreshNativePanels();
        }
    }
}
