using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SideDesk.Services.AgentGateway;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// Agent 会话记录存储单测（#592）。判据集中在「落盘往返 + 上限裁剪 + 标题」三处：
/// 它们是**写坏看不出来**的一类——裁剪写错的表现是「历史会话莫名少了一段」，
/// 归因时看不出是哪一步丢的。
/// 与 FaviconServiceTests 同族：用例内改写静态 DirOverride，同 Collection 串行防互踩（ADR-0003 缝隙）。
/// </summary>
[Collection("AgentSessionStoreSeam")]
public class AgentSessionStoreTests : IDisposable
{
    private readonly string _dir;
    private readonly string? _prev;

    public AgentSessionStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "sd-agent-sessions-" + Guid.NewGuid().ToString("N"));
        _prev = AgentSessionStore.DirOverride;
        AgentSessionStore.DirOverride = _dir;
    }

    public void Dispose()
    {
        AgentSessionStore.DirOverride = _prev;
        try { Directory.Delete(_dir, recursive: true); } catch { /* 目录已不在：清理是幂等的 */ }
    }

    [Fact]
    public void 落盘往返_消息与锚点都能读回()
    {
        var rec = AgentSessionStore.AppendMessage("s1", "claude", "user", "帮我看看这段代码");
        AgentSessionStore.AppendMessage("s1", "claude", "assistant", "好的");
        AgentSessionStore.SetEngineSessionId("s1", "engine-sid-9");

        var loaded = AgentSessionStore.Find("s1");
        Assert.NotNull(loaded);
        Assert.Equal(2, loaded!.Messages.Count);
        Assert.Equal("user", loaded.Messages[0].Role);
        Assert.Equal("claude", loaded.Engine);
        Assert.Equal("engine-sid-9", loaded.EngineSessionId);
    }

    [Fact]
    public void 文件不存在_按空表继续不抛()
    {
        Assert.Empty(AgentSessionStore.Load());
    }

    [Fact]
    public void 文件损坏_按空表继续不抛()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "agent-sessions.json"), "{ 这不是合法 JSON");
        Assert.Empty(AgentSessionStore.Load());
    }

    [Fact]
    public void 标题_取首条用户输入并压平空白与截断()
    {
        AgentSessionStore.AppendMessage("s1", "claude", "assistant", "先说话的是 AI");
        var rec = AgentSessionStore.AppendMessage("s1", "claude", "user", "  帮我   整理\n一下这段很长的文本内容用于测试截断行为  ");

        Assert.StartsWith("帮我 整理 一下这段很长的文本内容用于测试截断行为", rec.Title.Replace("…", ""));
        Assert.True(rec.Title.Length <= 41, $"标题应被截断，实得 {rec.Title.Length} 字");
    }

    [Fact]
    public void 标题_没有用户输入时用引擎名兜底()
    {
        var rec = AgentSessionStore.AppendMessage("s1", "claude", "assistant", "引擎自说自话");
        Assert.Equal("claude", rec.Title);
    }

    [Fact]
    public void 裁剪_按最近使用保留上限段数()
    {
        var records = Enumerable.Range(0, AgentSessionStore.MaxSessions + 5)
            .Select(i => new AgentSessionRecord($"s{i}", "claude", null, $"t{i}", i, i, new List<AgentSessionMessage>()))
            .ToList();

        var trimmed = AgentSessionStore.Trim(records);

        Assert.Equal(AgentSessionStore.MaxSessions, trimmed.Count);
        // 保留的是 LastUsedAt 最大的那批（最近用过的）
        Assert.Equal(AgentSessionStore.MaxSessions + 4, trimmed[0].CreatedAt);
        Assert.DoesNotContain(trimmed, r => r.CreatedAt < 5);
    }

    [Fact]
    public void 裁剪_每段只留最近若干条消息()
    {
        var messages = Enumerable.Range(0, AgentSessionStore.MaxMessagesPerSession + 10)
            .Select(i => new AgentSessionMessage("user", $"m{i}", i))
            .ToList();
        var records = new List<AgentSessionRecord> { new("s1", "claude", null, "t", 0, 0, messages) };

        var trimmed = AgentSessionStore.Trim(records);

        Assert.Equal(AgentSessionStore.MaxMessagesPerSession, trimmed[0].Messages.Count);
        // 丢的是**最旧**的：首条应是第 10 条（0..9 被丢掉）
        Assert.Equal("m10", trimmed[0].Messages[0].Text);
        Assert.Equal("m209", trimmed[0].Messages[^1].Text);
    }

    [Fact]
    public void 删除_按HostId移除()
    {
        AgentSessionStore.AppendMessage("s1", "claude", "user", "一");
        AgentSessionStore.AppendMessage("s2", "claude", "user", "二");
        AgentSessionStore.Remove("s1");

        Assert.Null(AgentSessionStore.Find("s1"));
        Assert.NotNull(AgentSessionStore.Find("s2"));
    }

    [Fact]
    public void 上游锚点_对不存在的会话写入返回null()
    {
        Assert.Null(AgentSessionStore.SetEngineSessionId("不存在", "sid"));
    }
}
