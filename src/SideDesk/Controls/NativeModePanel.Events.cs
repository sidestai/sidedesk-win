using System;
using System.Windows;

namespace SideDesk.Controls;

/// <summary>
/// NativeModePanel 的**面板级事件订阅**（partial——巨类冻结只减不增，新订阅在此生长）：
/// 主题/语言切换（重建所有面板——面板文案是渲染期取值，不重建就停留旧外观）
/// 与 **IsVisibleChanged**（折叠可见性，ADR-0018 §5——全库首个可见性信号点：
/// 面板隐藏时通知模块运行器主动撤退非运行态边车，可见时瞬恢复）。
/// </summary>
public partial class NativeModePanel
{
    private bool _appearanceSubscribed;

    /// <summary>订阅面板级事件（ctor 调一次；Unloaded 调 UnsubscribePanelEvents）。</summary>
    private void SubscribePanelEvents()
    {
        if (_appearanceSubscribed) return;
        _appearanceSubscribed = true;
        App.ThemeChanged += OnThemeChanged;
        Framework.Lang.Changed += NativeModePanel_LangChanged;
        IsVisibleChanged += NativeModePanel_IsVisibleChanged;
    }

    private void UnsubscribePanelEvents()
    {
        if (!_appearanceSubscribed) return;
        _appearanceSubscribed = false;
        App.ThemeChanged -= OnThemeChanged;
        Framework.Lang.Changed -= NativeModePanel_LangChanged;
        IsVisibleChanged -= NativeModePanel_IsVisibleChanged;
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

    /// <summary>
    /// 折叠可见性（ADR-0018 §5）：面板隐藏 → 非运行态模块边车**主动撤退**（即时回收，
    /// 不等空闲超时；快照保留）；面板可见 → 瞬恢复。运行中的番茄钟不撤退（计时语义优先，
    /// 它的进程回收由引擎自身的空闲退出兜底——运行中永不空闲退出）。
    /// </summary>
    private void NativeModePanel_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var visible = e.NewValue is bool b && b;
        foreach (var kv in _pomodoro)
            kv.Value.Service.OnPanelVisibility(visible);
        // DSH 卡：无"运行中不可撤退"语义（探测器，非计时器），隐藏即撤退（#176）
        foreach (var kv in _dsh)
            kv.Value.Service.OnPanelVisibility(visible);
    }
}
