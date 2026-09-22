using System;
using System.IO;
using System.Linq;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// MemoryStoreService 单测（#63 P1）：清洗/分段/分词/评分为纯函数断言；入库-召回-幂等走真实临时库。
/// 全部用例置于同一类：MemoryStoreService 为静态类，UseDatabase 换库须串行执行。
/// </summary>
public class MemoryStoreServiceTests : IDisposable
{
    private readonly string _db;

    public MemoryStoreServiceTests()
    {
        _db = Path.Combine(Path.GetTempPath(), "sd-mem-test-" + Path.GetRandomFileName() + ".db");
        MemoryStoreService.UseDatabase(_db);
    }

    public void Dispose()
    {
        try { MemoryStoreService.UseDatabase(_db); /* 触发不到也无妨 */ } catch { }
        try { if (File.Exists(_db)) File.Delete(_db); } catch { }
    }

    [Fact]
    public void 清洗_去HTML注释与折叠空行_保留代码围栏()
    {
        var md = "# T\r\n\r\n\r\n\r\n正文 <!-- secret --> 继续\r\n\r\n\r\n\r\n尾部";
        var cleaned = MemoryStoreService.CleanContent(md);
        Assert.DoesNotContain("secret", cleaned);
        Assert.DoesNotContain("<!--", cleaned);
        Assert.DoesNotContain("\n\n\n", cleaned);
        Assert.Contains("正文  继续", cleaned);
    }

    [Fact]
    public void 分段_标题优先切分_长段落按上限聚合()
    {
        var md = "开头段落。\n\n## 记忆设计\n" + string.Join("\n", Enumerable.Repeat("存储设计要点内容。", 60)) +
                 "\n\n## 召回策略\nLIKE 加上评分。";
        var chunks = MemoryStoreService.ChunkMarkdown(md, maxLen: 300);
        Assert.True(chunks.Count >= 3, $"expected >=3 chunks, got {chunks.Count}");
        Assert.Equal("记忆设计", chunks.First(c => c.Title == "记忆设计").Title);
        Assert.Contains(chunks, c => c.Title == "召回策略");
        // 段内容包含标题行本身（供召回与阅读）
        Assert.Contains("# 记忆设计", chunks.First(c => c.Title == "记忆设计").Content);
    }

    [Fact]
    public void 分段_空输入返回空列表()
    {
        Assert.Empty(MemoryStoreService.ChunkMarkdown(""));
        Assert.Empty(MemoryStoreService.ChunkMarkdown("   "));
    }

    [Fact]
    public void 分词_中英标点均可切_去重()
    {
        var toks = MemoryStoreService.TokenizeQuery("记忆 存储，storage: memory");
        Assert.Equal(new[] { "记忆", "存储", "storage", "memory" }, toks);
    }

    [Fact]
    public void 评分_标题命中三倍于内容命中()
    {
        var tokens = new[] { "记忆" };
        var titleHit = MemoryStoreService.ScoreChunk("无关内容", "记忆设计", tokens);
        var contentHit = MemoryStoreService.ScoreChunk("这里提到记忆一次", "其他标题", tokens);
        Assert.Equal(3, titleHit);
        Assert.Equal(1, contentHit);
        Assert.Equal(0, MemoryStoreService.ScoreChunk("无", "无", tokens));
    }

    [Fact]
    public void 入库召回幂等_真库往返_中文命中正确段落()
    {
        var md = "# 记忆设计\nmd 与 sqlite 双层存储，清洗后分段入库。\n\n# 召回策略\nv1 用 LIKE 候选加评分排序。";
        var n1 = MemoryStoreService.Ingest("test://doc1", "设计文档", md);
        Assert.True(n1 >= 2, $"expected >=2 chunks, got {n1}");

        var hits = MemoryStoreService.Recall("召回策略 LIKE", k: 3);
        Assert.NotEmpty(hits);
        Assert.Contains(hits, h => h.ChunkTitle == "召回策略");
        // 相关段落应排在无关段落前
        Assert.Equal("召回策略", hits[0].ChunkTitle);

        // 幂等：同内容再入库返回 0
        Assert.Equal(0, MemoryStoreService.Ingest("test://doc1", "设计文档", md));
        // 内容变化：重切（旧 chunk 清除，新 chunk 计数）
        var n2 = MemoryStoreService.Ingest("test://doc1", "设计文档", md + "\n\n# 新增段\n新增内容。");
        Assert.True(n2 > n1, $"re-ingest chunks {n2} should exceed {n1}");
        var hits2 = MemoryStoreService.Recall("新增段", k: 3);
        Assert.Contains(hits2, h => h.ChunkTitle == "新增段");
    }

    [Fact]
    public void 装配_上下文带来源标注()
    {
        MemoryStoreService.Ingest("test://ctx", "文档A", "# 段落一\n内容甲");
        var ctx = MemoryStoreService.BuildContext(MemoryStoreService.Recall("内容甲"));
        Assert.Contains("文档A", ctx);
        Assert.Contains("内容甲", ctx);
    }

    [Fact]
    public void LIKE特殊字符_不因通配符误匹配或抛错()
    {
        MemoryStoreService.Ingest("test://like", "转义", "# 转义\n100% 命中 _下划线_ 内容");
        // % 与 _ 作为查询词被转义后仅字面匹配，不膨胀通配
        var hits = MemoryStoreService.Recall("100%");
        Assert.NotEmpty(hits);
        Assert.Empty(MemoryStoreService.Recall("zzz不存在词"));
    }
}
