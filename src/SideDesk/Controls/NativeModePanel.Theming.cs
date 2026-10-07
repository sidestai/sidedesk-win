using System.Windows;

namespace SideDesk.Controls
{
    /// <summary>
    /// NativeModePanel 各分片共用的主题资源绑定助手（issue #368）。
    /// </summary>
    public partial class NativeModePanel
    {
        // 锚点：卡片分片经 ThemedRes.Res 链式绑定动态资源；扩展方法按语言规则只能住在静态类里
    }

    /// <summary>
    /// SetResourceReference 的链式写法：<c>new TextBlock { … }.Res(TextBlock.ForegroundProperty, "BrushTextMain")</c>。
    /// 动态引用沿逻辑树解析到 Application 资源，换肤实时跟随——替代快照式取键的存量写法。
    /// 窗口/弹窗场景同样有效：Window 挂到视觉树后即解析，主题切换时根级键被覆盖、引用自动刷新。
    /// </summary>
    internal static class ThemedRes
    {
        public static TElem Res<TElem>(this TElem el, DependencyProperty prop, string key) where TElem : FrameworkElement
        {
            el.SetResourceReference(prop, key);
            return el;
        }
    }
}
