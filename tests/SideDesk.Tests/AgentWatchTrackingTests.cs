using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// AGENT 卡任务跟踪过滤守卫（#877）：未配置（null）显示全部截断快照（兼容存量卡片）；
/// 配置后仅勾选键生效且保持「运行中在前」排序；管理面取不截断的 <see cref="AgentWatchService.AllSessions"/>。
/// 用固定会话的替身平台隔离，不触碰真实转录目录。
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

    private static AgentSession S(string id, AgentSessionStatus status, int minutesAgo) => new()
    {
        Platform = "Test Platform",
        PlatformId = "test-platform",
        SessionId = id,
        Title = id,
        ProjectName = "proj",
        ProjectPath = "",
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
    public void 跟踪键_平台与会话拼接()
    {
        Assert.Equal("test-platform:a", AgentWatchService.TrackKey(S("a", AgentSessionStatus.Idle, 1)));
    }

    [Fact]
    public void 未配置_显示全部且运行中在前()
    {
        using var service = ServiceWith(
            S("a", AgentSessionStatus.Idle, 1),
            S("b", AgentSessionStatus.Running, 5),
            S("c", AgentSessionStatus.Idle, 0));

        var shown = service.ForCard(null);
        Assert.Equal(new[] { "b", "c", "a" }, shown.Select(s => s.SessionId).ToArray());
    }

    [Fact]
    public void 配置后_仅勾选生效且保持运行中在前()
    {
        using var service = ServiceWith(
            S("a", AgentSessionStatus.Idle, 1),
            S("b", AgentSessionStatus.Running, 5),
            S("c", AgentSessionStatus.Idle, 0));

        var shown = service.ForCard(new List<string> { "test-platform:a", "test-platform:b" });
        Assert.Equal(new[] { "b", "a" }, shown.Select(s => s.SessionId).ToArray());
    }

    [Fact]
    public void 空勾选_一个都不显示()
    {
        using var service = ServiceWith(S("a", AgentSessionStatus.Idle, 1));
        Assert.Empty(service.ForCard(new List<string>()));
    }

    [Fact]
    public void 管理面全量不截断_卡片快照截断()
    {
        var many = Enumerable.Range(0, 65).Select(i => S("s" + i, AgentSessionStatus.Idle, i)).ToArray();
        using var service = ServiceWith(many);

        Assert.Equal(65, service.AllSessions.Count);
        Assert.Equal(60, service.Sessions.Count);
        // 勾选落在截断线之外的会话也能上卡（管理面全量里过滤）
        var shown = service.ForCard(new List<string> { "test-platform:s64" });
        Assert.Equal(new[] { "s64" }, shown.Select(s => s.SessionId).ToArray());
    }
}