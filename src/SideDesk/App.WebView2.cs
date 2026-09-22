using System;
using System.Windows;

namespace SideDesk;

/// <summary>
/// App 的 WebView2 生命周期分片（#90 批 2 从主文件拆出，红线 8：巨类改动优先拆 partial）：
/// WebView2 控件持有事件循环，退出前不释放会吊住进程——这里统一遍历可视树释放两种宿主形态。
/// </summary>
public partial class App
{
        /// <summary>释放所有打开窗口中的 WebView2 控件（必须在退出前调用，否则 WebView2 运行时会阻止进程结束）</summary>
        private void DisposeAllWebView2()
        {
            try
            {
                foreach (Window w in Windows)
                    DisposeWebView2InVisualTree(w);
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[App] WebView2 dispose error: {ex.Message}");
            }
        }

        private void DisposeWebView2InVisualTree(System.Windows.DependencyObject parent)
        {
            int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is Microsoft.Web.WebView2.Wpf.WebView2 wv2)
                {
                    try { wv2.Dispose(); } catch { }
                }
                // 视觉宿主版是独立类型（不是 WebView2 子类）：便签预览（#87）用它，
                // 漏掉这一支 = 退出时进程被 WebView2 事件循环吊住退不掉
                else if (child is Microsoft.Web.WebView2.Wpf.WebView2CompositionControl wvc)
                {
                    try { wvc.Dispose(); } catch { }
                }
                DisposeWebView2InVisualTree(child);
            }
        }
}
