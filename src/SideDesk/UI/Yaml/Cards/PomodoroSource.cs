using System;
using SideDesk.Services.Modules;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>
/// 番茄钟卡片的数据源（P3 Sidecar 批次）：把 <see cref="PomodoroModuleService"/> 的快照
/// 投成绑定词表。文案全部来自**既有**词典键（本次迁移零新增 i18n 键）。
///
/// <para>Changed 由服务的 MirrorChanged（后台线程，每秒）驱动；渲染器负责切 UI 线程。</para>
/// </summary>
public sealed class PomodoroSource : IUiDataSource
{
    private readonly PomodoroModuleService _svc;

    public PomodoroSource(PomodoroModuleService svc)
    {
        _svc = svc;
        _svc.MirrorChanged += () => Changed?.Invoke();
    }

    public event Action? Changed;

    /// <summary>模式 → 词典标签（迁移自旧 GetPomodoroModeLabel，逐键一致）。</summary>
    public static string ModeLabel(string mode) => mode switch
    {
        "ShortBreak" => Framework.Lang.T("common.shortBreak"),
        "LongBreak" => Framework.Lang.T("common.longBreak"),
        _ => Framework.Lang.T("common.pomodoro"),
    };

    public bool TryGet(string path, out object? value)
    {
        var s = _svc.Snapshot;
        switch (path)
        {
            case "pm.snapshot":
                value = s;
                return true;

            case "pm.modeLabel":
                value = ModeLabel(s.Mode) + " ▾";
                return true;

            case "pm.toggleLabel":
                value = Framework.Lang.T(s.IsRunning ? "common.pause" : "common.start");
                return true;

            case "pm.ready":
                // if 求值按字符串 "true"（Ordinal）判——必须给 BoolStr 形态：bool.ToString()
                // 是 "True"，Ordinal 比对恒不等，条件节点会被整棵丢弃。pm.ready/pm.failed
                // 两个条件按钮因此自 P3 起从未渲染（issue #183）。同约定见 ScreenTimeSource。
                value = BoolStr(s.Ready);
                return true;

            case "pm.failed":
                value = BoolStr(s.Failure != null);
                return true;

            case "pm.statusText":
                // 降级态优先：边界失败的原因占状态行（Retryable 与否见按钮 pm.retry）
                if (s.Failure != null)
                {
                    var firstLine = s.Failure.Split('\n')[0];
                    value = "⚠ " + firstLine;
                }
                else
                {
                    var modeText = s.Mode switch
                    {
                        "ShortBreak" => Framework.Lang.T("nativePanel.onShortBreak"),
                        "LongBreak" => Framework.Lang.T("nativePanel.onLongBreak"),
                        _ => Framework.Lang.T("nativePanel.focusing"),
                    };
                    value = s.IsRunning
                        ? $"🍅 × {s.CompletedCount}  |  {modeText}"
                        : $"🍅 × {s.CompletedCount}";
                }
                return true;

            default:
                value = null;
                return false;
        }
    }

    private static string BoolStr(bool b) => b ? "true" : "false";
}
