using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// AGENT 卡项目聚合与跟踪过滤守卫（#877）：同平台同项目路径的会话聚合成一行（运行数累加）；
/// 未配置（null）显示全部项目（截断快照，兼容存量卡片）；配置后仅勾选键生效且保持「运行中在前」排序；
/// 管理面取不截断的 <see cref="AgentWatchService.AllProjects"/>。用固定会话的替身平台隔离，不触碰真实转录目录。
/// </summary>
public sealed class AgentWatchTrackingTests
{
    /// <summary>Scan 返回固定会话的替身平台（其余行为不参与本组用例）。</summary>
    private sealed class FixedPlatform : AgentPlatform
    {
        private readonly IReadOnlyList<AgentSession> _sessions;
        public FixedPlatform(IReadOnlyList<AgentSession> sessions) => _sessions = sessions;
        public override string Id => "test-platform";
        public override string DisplayName => "Test Platform";
        protected override string ConfigDir => "";
        protected override JObject BuildHandler(string url) => new();
        public override IReadOnlyList<AgentSession> Scan() => _sessions;
    }

    private static AgentSession S(string id, AgentSessionStatus status, int minutesAgo, string project = "proj") => new()
    {
        Platform = "Test Platform",
        PlatformId = "test-platform",
        SessionId = id,
        Title = id,
        ProjectName = project,
        ProjectPath = "/projects/" + project,
        Status = status,
        LastActivity = DateTime.Now.AddMinutes(-minutesAgo)
    };

    private static AgentWatchService ServiceWith(params AgentSession[] sessions)
    {
        var service = new AgentWatchService(new[] { new FixedPlatform(sessions) });
        // 触发一次扫描对账（键不存在于会话集合，只起扫描作用，不改任何会话状态）
        service.ApplyHookEvent("test-platform", "scan-trigger", "Stop");
        return service;
    }

    [Fact]
    public void 项目键_平台与项目路径拼接()
    {
        var p = new AgentProject { PlatformId = "test-platform", ProjectPath = "/projects/proj" };
        Assert.Equal("test-platform:/projects/proj", AgentWatchService.ProjectKey(p));
    }

    [Fact]
    public void 同项目会话聚合_运行数累加且状态取运行中()
    {
        using var service = ServiceWith(
            S("a", AgentSessionStatus.Running, 1),
            S("b", AgentSessionStatus.Idle, 2));

        var projects = service.AllProjects;
        Assert.Single(projects);
        Assert.Equal(1, projects[0].RunningCount);
        Assert.Equal(2, projects[0].TotalCount);
        Assert.Equal(AgentSessionStatus.Running, projects[0].Status);
    }

    [Fact]
    public void 未配置_显示全部项目且运行中在前()
    {
        using var service = ServiceWith(
            S("a", AgentSessionStatus.Idle, 1, "alpha"),
            S("b", AgentSessionStatus.Running, 5, "beta"),
            S("c", AgentSessionStatus.Idle, 0, "gamma"));

        var shown = service.ProjectsForCard(null);
        Assert.Equal(new[] { "beta", "gamma", "alpha" }, shown.Select(p => p.ProjectName).ToArray());
    }

    [Fact]
    public void 配置后_仅勾选项目生效且保持运行中在前()
    {
        using var service = ServiceWith(
            S("a", AgentSessionStatus.Idle, 1, "alpha"),
            S("b", AgentSessionStatus.Running, 5, "beta"),
            S("c", AgentSessionStatus.Idle, 0, "gamma"));

        var shown = service.ProjectsForCard(new List<string>
        {
            "test-platform:/projects/alpha",
            "test-platform:/projects/beta"
        });
        Assert.Equal(new[] { "beta", "alpha" }, shown.Select(p => p.ProjectName).ToArray());
    }

    [Fact]
    public void 空勾选_一个都不显示()
    {
        using var service = ServiceWith(S("a", AgentSessionStatus.Idle, 1));
        Assert.Empty(service.ProjectsForCard(new List<string>()));
    }

    [Fact]
    public void 管理面全量不截断_卡片快照截断()
    {
        var many = Enumerable.Range(0, 65).Select(i => S("s" + i, AgentSessionStatus.Idle, i, "p" + i)).ToArray();
        using var service = ServiceWith(many);

        Assert.Equal(65, service.AllProjects.Count);
        Assert.Equal(60, service.ProjectsForCard(null).Count);
        // 勾选落在截断线之外的项目也能上卡（管理面全量里过滤）
        var shown = service.ProjectsForCard(new List<string> { "test-platform:/projects/p64" });
        Assert.Equal(new[] { "p64" }, shown.Select(p => p.ProjectName).ToArray());
    }

    [Fact]
    public void 已完成聚合_无运行时徽标取完成数_有运行时运行优先()
    {
        using var done = ServiceWith(
            S("a", AgentSessionStatus.Completed, 1),
            S("b", AgentSessionStatus.Completed, 2),
            S("c", AgentSessionStatus.Idle, 3));
        var p = done.AllProjects.Single();
        Assert.Equal(AgentSessionStatus.Completed, p.Status);
        Assert.Equal(2, p.CompletedCount);
        Assert.Equal(2, p.BadgeCount);

        using var mixed = ServiceWith(
            S("a", AgentSessionStatus.Completed, 1),
            S("b", AgentSessionStatus.Running, 2));
        var q = mixed.AllProjects.Single();
        Assert.Equal(AgentSessionStatus.Running, q.Status);
        Assert.Equal(1, q.BadgeCount);   // 运行优先：数字取运行数而非完成数
    }

    [Fact]
    public void 排序_运行在前其次已完成其余按活动()
    {
        using var service = ServiceWith(
            S("a", AgentSessionStatus.Idle, 0, "alpha"),
            S("b", AgentSessionStatus.Completed, 5, "beta"),
            S("c", AgentSessionStatus.Running, 9, "gamma"));
        Assert.Equal(new[] { "gamma", "beta", "alpha" },
            service.ProjectsForCard(null).Select(p => p.ProjectName).ToArray());
    }
}