using SideDesk.Framework;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using SideDesk.Models;
using SideDesk.Services.Modules;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;

namespace SideDesk.Controls;

/// <summary>
/// 「番茄闹钟」卡片的宿主侧（P3 Sidecar 批次）：构建声明式卡片（resources/ui/cards/pomodoro.yaml），
/// 一卡一边车（<see cref="PomodoroModuleService"/>），模式切换/重置下拉与设置入口留在宿主
/// （混合形态，同 daily-activity 的既有约定）。
///
/// <para><b>生命周期</b>（ADR-0018 §5 懒激活）：卡片首次渲染才 spawn 边车；重绘复用同一运行器
/// —— 事件订阅与 PhaseEnded 挂接都在创建时一次完成，渲染路径只做取用。运行器随面板实例
/// 存续（空闲退出/折叠挂起属后续生命周期批次，见 ADR-0018 §5 未决项）。</para>
/// </summary>
public partial class NativeModePanel
{
    /// <summary>面板实例级的番茄钟运行器（键 = 卡片项）。跨重绘复用，避免每次渲染重生边车。</summary>
    private readonly Dictionary<PanelItem, (PomodoroModuleService Service, PomodoroSource Source)> _pomodoro = new();

    private UIElement BuildPomodoroCard(PanelItem item)
    {
        item.Pomodoro ??= new PomodoroSettings();
        item.Pomodoro.EnsureTodayCount();
        var (svc, source) = GetOrCreatePomodoro(item);

        // 懒激活：失败不阻塞构建 —— 降级原因进快照，卡片经 pm.failed/pm.statusText 显形 + 重试按钮
        _ = Task.Run(async () =>
        {
            try { await svc.EnsureStartedAsync().ConfigureAwait(false); }
            catch { /* 边界失败已记录在 Snapshot.Failure */ }
        });

        UIElement? anchor = null;   // 模式菜单的弹出轨点（卡片根），Build 后回填
        var actions = new DelegateUiActionHost(action =>
        {
            switch (action)
            {
                case "pm.toggle":
                    _ = svc.ToggleAsync();
                    CardCtx.ConfigManager?.Save();
                    return true;
                case "pm.modeMenu":
                    OpenPomodoroModeMenu(item, svc, anchor);   // 实现在 NativeModePanel.Pomodoro.cs（基线文件）
                    return true;
                case "pm.retry":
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

        var cardView = UiCardHost.Build("pomodoro", source, actions, out var reason);
        if (cardView == null)
            return DeclFailedTip("pomodoro", reason);
        anchor = cardView.Element;

        var module = CreateModuleControl(Framework.Lang.T("nativePanel.pomodoro"), item);
        var settingsMi = new MenuItem { Header = Framework.Lang.T("nativePanel.pomodoroSettings") };
        settingsMi.Click += (s, e) =>
        {
            ShowPomodoroSettingsDialog(item);          // 模态：返回即已保存
            _ = svc.PushConfigAsync();                 // 新配置推给边车（运行中安全，按契约收敛）
        };
        module.AddCustomMenuItem(settingsMi);
        module.SetContent(cardView.Element);
        return module;
    }

    /// <summary>取或建（订阅只在创建时挂一次，重绘不会重复提醒/重复刷帧）。</summary>
    private (PomodoroModuleService Service, PomodoroSource Source) GetOrCreatePomodoro(PanelItem item)
    {
        if (_pomodoro.TryGetValue(item, out var hit)) return hit;
        var svc = new PomodoroModuleService(item.Pomodoro!);
        var src = new PomodoroSource(svc);
        svc.PhaseEnded += endedMode =>
            UiDispatch.Post(new Action(() => OnPomodoroPhaseEnded(item, endedMode)));
        _pomodoro[item] = (svc, src);
        return (svc, src);
    }

    /// <summary>
    /// 阶段结束（宿主侧的一半：提醒/每日活跃/落盘/页签重绘。完成计数与阶段推进在模块侧）。
    /// 迁移自旧 OnPomodoroPhaseComplete，语义逐项保留。
    /// </summary>
    private void OnPomodoroPhaseEnded(PanelItem item, string endedMode)
    {
        var p = item.Pomodoro;
        if (p == null) return;
        bool wasWork = endedMode == "Work";

        if (wasWork)
        {
            // 每日活跃记录：固定向内置类型「番茄」当日数值 +1（与旧实现同点）
            string? corpId = CardCtx.CurrentConfig?.OwnerType == "team" ? CardCtx.CurrentConfig?.CorpId : null;
            _ = Composition.AppContainer.Resolve<Services.DailyActivityService>().AddAsync(corpId, Services.DailyActivityTypes.Pomodoro, DateTime.Now, 1);
        }

        if (p.RemindFlash) FlashMainWindow();
        if (p.RemindPopup) ShowPomodoroPopup(wasWork, p);

        CardCtx.ConfigManager?.Save();
        RenderPanels();   // 页签样式引用不在此作用域，与旧实现同因整卡重绘
    }
}
