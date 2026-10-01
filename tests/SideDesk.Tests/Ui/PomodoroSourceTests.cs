using System;
using SideDesk.Models;
using SideDesk.Services.Modules;
using SideDesk.UI.Yaml.Cards;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// 番茄钟卡片数据源的绑定词表（P3 Sidecar 批次）：快照 → pm.* 字段映射，
/// 文案键与旧 widget 逐键一致（common.pomodoro/shortBreak/longBreak、nativePanel.focusing 等）。
/// </summary>
public class PomodoroSourceTests
{
    private static (PomodoroModuleService Svc, PomodoroSource Src) Make()
    {
        var svc = new PomodoroModuleService(new PomodoroSettings());
        return (svc, new PomodoroSource(svc));
    }

    [Fact]
    public void 快照直通与连接态()
    {
        var (svc, src) = Make();
        // if 求值按字符串 "true"（Ordinal）判——条件绑定词必须是 BoolStr 字面形态，不能是裸 bool：
        // "True" 恒不等于 "true"，条件节点会被整棵丢弃（issue #183，番茄钟卡两个条件按钮从未渲染）
        Assert.True(src.TryGet("pm.ready", out var ready) && (string)ready! == "false");
        Assert.True(src.TryGet("pm.failed", out var failed) && (string)failed! == "false");
        Assert.Same(svc.Snapshot, src.TryGet("pm.snapshot", out var snap) ? snap : null);

        svc.Snapshot.Ready = true;
        Assert.True(src.TryGet("pm.ready", out ready) && (string)ready! == "true");

        svc.Snapshot.Failure = "SidecarSpawnFailed: 模块产物缺失";
        Assert.True(src.TryGet("pm.failed", out failed) && (string)failed! == "true");
        Assert.StartsWith("⚠ ", src.TryGet("pm.statusText", out var st) ? (string)st! : "");
    }

    [Fact]
    public void 模式标签_与旧实现逐键一致()
    {
        Assert.Equal(Framework.Lang.T("common.pomodoro"), PomodoroSource.ModeLabel("Work"));
        Assert.Equal(Framework.Lang.T("common.shortBreak"), PomodoroSource.ModeLabel("ShortBreak"));
        Assert.Equal(Framework.Lang.T("common.longBreak"), PomodoroSource.ModeLabel("LongBreak"));
        // 未知模式回落番茄钟（旧行为：_ => common.pomodoro）
        Assert.Equal(Framework.Lang.T("common.pomodoro"), PomodoroSource.ModeLabel("???"));
    }

    [Fact]
    public void 绑定字段_按钮与状态行()
    {
        var (svc, src) = Make();
        var s = svc.Snapshot;
        s.Ready = true;
        s.Mode = "Work";
        s.IsRunning = false;
        s.CompletedCount = 3;

        Assert.Equal(Framework.Lang.T("common.start"), src.TryGet("pm.toggleLabel", out var tl) ? tl! : null);
        // 注意：modeLabel 带下拉箭头（迁移自旧 modeBtn.Content）
        Assert.Equal(Framework.Lang.T("common.pomodoro") + " ▾", src.TryGet("pm.modeLabel", out var ml) ? ml! : null);
        Assert.Equal($"🍅 × 3", src.TryGet("pm.statusText", out var st) ? st! : null);

        s.IsRunning = true;
        Assert.Equal(Framework.Lang.T("common.pause"), src.TryGet("pm.toggleLabel", out tl) ? tl! : null);
        Assert.Equal($"🍅 × 3  |  {Framework.Lang.T("nativePanel.focusing")}",
            src.TryGet("pm.statusText", out st) ? st! : null);

        s.Mode = "ShortBreak";
        s.IsRunning = false;
        Assert.Equal(Framework.Lang.T("common.shortBreak") + " ▾", src.TryGet("pm.modeLabel", out ml) ? ml! : null);
        Assert.Equal($"🍅 × 3", src.TryGet("pm.statusText", out st) ? st! : null);
    }

    [Fact]
    public void 未知路径_返回false不抛()
    {
        var (_, src) = Make();
        Assert.False(src.TryGet("pm.nope", out var v));
        Assert.Null(v);
    }
}
