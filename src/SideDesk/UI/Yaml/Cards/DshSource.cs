using System;
using SideDesk.Services.Modules;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>
/// DSH 卡片的数据源（#176）：把 <see cref="DshModuleService"/> 的快照投成绑定词表。
/// 文案尽量复用既有键（common.open/common.stopped）；新增键仅 dsh.* 三个。
///
/// <para>Changed 由服务的 MirrorChanged（后台线程）驱动；渲染器负责切 UI 线程。</para>
/// </summary>
public sealed class DshSource : IUiDataSource
{
    private readonly DshModuleService _svc;

    public DshSource(DshModuleService svc)
    {
        _svc = svc;
        _svc.MirrorChanged += () => Changed?.Invoke();
    }

    public event Action? Changed;

    /// <summary>三态 → 词典标签（not_installed/stopped/running；测试直接钉此映射）。</summary>
    public static string StateLabel(string state) => state switch
    {
        "running" => Framework.Lang.T("dsh.running"),
        "stopped" => Framework.Lang.T("common.stopped"),
        _ => Framework.Lang.T("dsh.notInstalled"),
    };

    public bool TryGet(string path, out object? value)
    {
        var s = _svc.Snapshot;
        switch (path)
        {
            case "ds.state":
                value = s.State;
                return true;

            case "ds.statusText":
                // 降级态优先：边界失败的原因占状态行（重试按钮 ds.retry）
                if (s.Failure != null)
                {
                    value = "⚠ " + s.Failure.Split('\n')[0];
                }
                else
                {
                    value = StateLabel(s.State) + (string.IsNullOrEmpty(s.Detail) ? "" : $"  |  {s.Detail}");
                }
                return true;

            case "ds.openLabel":
                value = Framework.Lang.T("common.open");
                return true;

            case "ds.retryLabel":
                value = Framework.Lang.T("common.retry");
                return true;

            case "ds.scanLabel":
                value = Framework.Lang.T("aienv.rescan");
                return true;

            case "ds.ready":
                // if 求值按字符串 "true"（Ordinal）判——必须给 BoolStr 形态（bool.ToString()
                // 是 "True"，条件节点永不渲染；PomodoroSource 的 pm.ready/pm.failed 正踩此坑）
                value = BoolStr(s.Ready);
                return true;

            case "ds.failed":
                value = BoolStr(s.Failure != null);
                return true;

            default:
                value = null;
                return false;
        }
    }

    private static string BoolStr(bool b) => b ? "true" : "false";
}
