using System.Collections.Generic;
using System.Linq;
using SideDesk.Services.Market;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// AgentToolMarketCatalog 纯函数测试：Parse 容错与集合兜底、Filter 关键字。
/// </summary>
public class AgentToolMarketCatalogTests
{
    private const string CatalogJson = """
    {
        "schemaVersion": 1,
        "generatedAt": "2026-10-07T00:00:00Z",
        "tools": [
            {
                "id": "claude",
                "name": "Claude Code",
                "nameI18n": null,
                "vendor": "Anthropic",
                "description": "官方终端编码代理",
                "detectExes": ["claude", "claude.cmd"],
                "install": { "kind": "npm", "package": "@anthropic-ai/claude-code", "displayCommand": "npm install -g @anthropic-ai/claude-code" },
                "channels": ["cli"],
                "inGatewayRegistry": true,
                "tags": ["coding"]
            },
            {
                "id": "qoder",
                "name": "Qoder",
                "vendor": "Alibaba"
            }
        ]
    }
    """;

    // ── Parse ─────────────────────────────────────────────────────────

    [Fact]
    public void Parse_空文本_返回空目录()
    {
        Assert.Empty(AgentToolMarketCatalog.Parse("").Tools);
        Assert.Empty(AgentToolMarketCatalog.Parse("   ").Tools);
    }

    [Fact]
    public void Parse_坏JSON_返回空目录()
    {
        Assert.Empty(AgentToolMarketCatalog.Parse("{bad json").Tools);
    }

    [Fact]
    public void Parse_正常_字段齐全且缺省容错()
    {
        var cat = AgentToolMarketCatalog.Parse(CatalogJson);

        Assert.Equal(2, cat.Tools.Count);
        var claude = cat.Tools[0];
        Assert.True(claude.Install.IsNpm);
        Assert.Equal("@anthropic-ai/claude-code", claude.Install.Package);
        Assert.True(claude.InGatewayRegistry);

        // 缺省条目：install 兜底 manual、集合兜底空表、i18n 兜底空字典
        var qoder = cat.Tools[1];
        Assert.False(qoder.Install.IsNpm);
        Assert.Empty(qoder.DetectExes);
        Assert.Empty(qoder.Channels);
        Assert.Empty(qoder.Tags);
        Assert.NotNull(qoder.NameI18n);
    }

    // ── Filter ────────────────────────────────────────────────────────

    [Fact]
    public void Filter_空关键字_返回全部()
    {
        var cat = AgentToolMarketCatalog.Parse(CatalogJson);
        Assert.Equal(2, AgentToolMarketCatalog.Filter(cat.Tools, null).Count);
        Assert.Equal(2, AgentToolMarketCatalog.Filter(cat.Tools, "  ").Count);
    }

    [Fact]
    public void Filter_按名称厂商标签通道匹配()
    {
        var cat = AgentToolMarketCatalog.Parse(CatalogJson);
        Assert.Single(AgentToolMarketCatalog.Filter(cat.Tools, "claude"));
        Assert.Single(AgentToolMarketCatalog.Filter(cat.Tools, "anthropic"));
        Assert.Single(AgentToolMarketCatalog.Filter(cat.Tools, "CODING"));
        Assert.Single(AgentToolMarketCatalog.Filter(cat.Tools, "cli"));
        Assert.Empty(AgentToolMarketCatalog.Filter(cat.Tools, "不存在的词"));
    }
}
