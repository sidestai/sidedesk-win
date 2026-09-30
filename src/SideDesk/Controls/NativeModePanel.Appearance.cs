using System;
using System.Windows;

namespace SideDesk.Controls;

/// <summary>
/// NativeModePanel 的**外观切换订阅**（partial——巨类冻结只减不增，新订阅在此生长）：
/// 主题与语言切换都走「重建所有面板」一条路（面板文案是渲染期取值，不重建就停留旧外观）。
/// 语言切换此前**全库零订阅**（#150）——C# 构建的 50 个 UI 文件里，这里是用户最主要的一面。
/// </summary>
public partial class NativeModePanel
{
    private bool _appearanceSubscribed;

    /// <summary>订阅主题与语言切换（ctor 调一次；Unloaded 调 UnsubscribeAppearanceEvents）。</summary>
    private void SubscribeAppearanceEvents()
    {
        if (_appearanceSubscribed) return;
        _appearanceSubscribed = true;
        App.ThemeChanged += OnThemeChanged;
        Framework.Lang.Changed += NativeModePanel_LangChanged;
    }

    private void UnsubscribeAppearanceEvents()
    {
        if (!_appearanceSubscribed) return;
        _appearanceSubscribed = false;
        App.ThemeChanged -= OnThemeChanged;
        Framework.Lang.Changed -= NativeModePanel_LangChanged;
    }

    private void OnThemeChanged()
    {
        // 主题切换时所有面板各自重建，属仅展示重渲染，不广播给其他侧边栏
        _suppressBarBroadcast = true;
        try { RenderPanels(); }
        finally { _suppressBarBroadcast = false; }
    }

    private void NativeModePanel_LangChanged()
    {
        try { RenderPanels(); }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[NativeModePanel] 语言切换重绘失败：{ex.Message}");
        }
    }
}
