using System;
using SideDesk.Services.Modules;
using SideDesk.UI.Yaml.Cards;
using Xunit;

namespace SideDesk.Tests.Ui;

/// <summary>
/// DSH 卡片数据源的绑定词表（#176）：快照 → ds.* 字段映射。
/// 文案键复用既有词（common.retry/open、aienv.rescan），新增仅 dsh.running/dsh.notInstalled。
/// </summary>
public class DshSourceTests
{
    private static (DshModuleService Svc, DshSource Src) Make()
    {
        var svc = new DshModuleService();
        return (svc, new DshSource(svc));
    }

    [Fact]
    public void 三态标签_逐键一致()
    {
        Assert.Equal(Framework.Lang.T("dsh.notInstalled"), DshSource.StateLabel("not_installed"));
        Assert.Equal(Framework.Lang.T("common.stopped"), DshSource.StateLabel("stopped"));
        Assert.Equal(Framework.Lang.T("dsh.running"), DshSource.StateLabel("running"));
        // 未知态回落未安装（探测不到 = 对用户而言就是未安装，契约 README 同口径）
        Assert.Equal(Framework.Lang.T("dsh.notInstalled"), DshSource.StateLabel("???"));
    }

    [Fact]
    public void 快照直通与连接态()
    {
        var (svc, src) = Make();
        // if 求值按字符串 "true"（Ordinal）判——绑定词必须是 BoolStr 形态，不是 bool（"True" 恒不渲染）
        Assert.True(src.TryGet("ds.ready", out var ready) && (string)ready! == "false");
        Assert.True(src.TryGet("ds.failed", out var failed) && (string)failed! == "false");

        svc.Snapshot.Ready = true;
        Assert.True(src.TryGet("ds.ready", out ready) && (string)ready! == "true");

        svc.Snapshot.State = "running";
        Assert.True(src.TryGet("ds.state", out var state) && "running".Equals(state));

        // statusText：干净态 = 状态标签（detail 为空不追加）
        svc.Snapshot.Detail = null;
        var clean = src.TryGet("ds.statusText", out var st1) ? (string)st1! : "";
        Assert.Equal(Framework.Lang.T("dsh.running"), clean);

        // detail 非空追加竖线段
        svc.Snapshot.Detail = "已发送 dsh://open";
        var withDetail = src.TryGet("ds.statusText", out var st2) ? (string)st2! : "";
        Assert.Contains("已发送 dsh://open", withDetail);

        // 降级态：Failure 优先且带 ⚠ 前缀
        svc.Snapshot.Failure = "SidecarSpawnFailed: 模块产物缺失";
        Assert.True(src.TryGet("ds.failed", out failed) && (string)failed! == "true");
        Assert.StartsWith("⚠ ", src.TryGet("ds.statusText", out var st3) ? (string)st3! : "");
    }

    [Fact]
    public void 动作标签_复用既有键()
    {
        var (svc, src) = Make();
        Assert.Equal(Framework.Lang.T("common.open"), src.TryGet("ds.openLabel", out var v1) ? v1 : null);
        Assert.Equal(Framework.Lang.T("common.retry"), src.TryGet("ds.retryLabel", out var v2) ? v2 : null);
        Assert.Equal(Framework.Lang.T("aienv.rescan"), src.TryGet("ds.scanLabel", out var v3) ? v3 : null);
        // 未知路径：出参 null 且返回 false（IUiDataSource 契约）
        Assert.False(src.TryGet("ds.nope", out var v4) && v4 != null);
    }
}
