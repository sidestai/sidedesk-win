using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Models;
using SideDesk.Services.Modules;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;

namespace SideDesk.Controls;

/// <summary>
/// 「DeepSeek DSH」卡片的宿主侧（#176）：构建声明式卡片（resources/ui/cards/dsh.yaml），
/// 一卡一边车（<see cref="DshModuleService"/>）。打开/重扫动作留在宿主，探测/激活在模块
/// （contracts/dsh/v1/ 所有权表）。
///
/// <para><b>生命周期</b>（ADR-0018 §5 懒激活）：卡片首次渲染才 spawn 边车；重绘复用同一运行器。
/// 面板隐藏即主动撤退（无"运行中不可撤退"语义——卡片是探测器不是计时器）。</para>
/// </summary>
public partial class NativeModePanel
{
    /// <summary>面板实例级的 DSH 运行器（键 = 卡片项）。跨重绘复用，避免每次渲染重生边车。</summary>
    private readonly Dictionary<PanelItem, (DshModuleService Service, DshSource Source)> _dsh = new();

    private UIElement BuildDshCard(PanelItem item)
    {
        var (svc, source) = GetOrCreateDsh(item);

        // 懒激活：失败不阻塞构建 —— 降级原因进快照，卡片经 ds.failed/ds.statusText 显形 + 重试按钮
        _ = Task.Run(async () =>
        {
            try { await svc.EnsureStartedAsync().ConfigureAwait(false); }
            catch { /* 边界失败已记录在 Snapshot.Failure */ }
        });

        var actions = new DelegateUiActionHost(action =>
        {
            switch (action)
            {
                case "ds.open":
                    _ = svc.OpenAsync();
                    return true;
                case "ds.scan":
                    _ = svc.ScanAsync();
                    return true;
                case "ds.retry":
                    _ = Task.Run(async () =>
                    {
                        try { await svc.RestartAsync().ConfigureAwait(false); }
                        catch { /* 再次失败仍走降级态 */ }
                    });
                    return true;
                default:
                    return false;
            }
        });

        var cardView = UiCardHost.Build("dsh", source, actions, out var reason);
        if (cardView == null)
            return DeclFailedTip("dsh", reason);

        var module = CreateModuleControl(Framework.Lang.T("nativePanel.dsh"), item);
        module.SetContent(cardView.Element);
        return module;
    }

    /// <summary>取或建（订阅只在创建时挂一次，重绘不会重复刷帧）。</summary>
    private (DshModuleService Service, DshSource Source) GetOrCreateDsh(PanelItem item)
    {
        if (_dsh.TryGetValue(item, out var hit)) return hit;
        var svc = new DshModuleService();
        var src = new DshSource(svc);
        _dsh[item] = (svc, src);
        return (svc, src);
    }

    /// <summary>添加 DSH 状态卡（#176）：探测/启动聚焦 DeepSeek DSH 桌面版。
    /// 放 partial 而非 xaml.cs——巨类基线只减不增（ADR-0011），菜单区两行接线除外。</summary>
    private void AddDshPanel_Click(object sender, RoutedEventArgs e)
    {
        if (_currentWindowConfig == null || _configManager == null) return;
        var newPanel = new PanelItem
        {
            Type = PanelType.Dsh,
            Title = Framework.Lang.T("nativePanel.dsh")
        };
        AddTopLevelPanel(newPanel);
    }
}
