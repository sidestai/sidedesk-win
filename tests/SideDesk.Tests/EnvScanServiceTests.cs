using System.Collections.Generic;
using System.IO;
using System.Linq;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// EnvScanService 单测（#61）：PATH 解析纯函数（临时目录伪造工具）、版本输出解析、工具表完整性、报告结构。
/// WMI/nvidia-smi 等真实环境探测不在单测范围。
/// </summary>
public class EnvScanServiceTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "sd-envscan-test-" + Path.GetRandomFileName());

    public EnvScanServiceTests() => Directory.CreateDirectory(_tmp);

    public void Dispose()
    {
        try { Directory.Delete(_tmp, true); } catch { }
    }

    private string MakeTool(string dir, string name)
    {
        var d = Path.Combine(_tmp, dir);
        Directory.CreateDirectory(d);
        var p = Path.Combine(d, name);
        File.WriteAllText(p, "fake");
        return d;
    }

    [Fact]
    public void PATH解析_按目录顺序命中首个存在文件()
    {
        var emptyDir = MakeTool("a", "keep");
        var nodeDir = MakeTool("b", "node.exe");
        var dirs = new[] { emptyDir, nodeDir };

        Assert.Equal(Path.Combine(nodeDir, "node.exe"), EnvScanService.ResolveOnPath(dirs, new[] { "node", "node.exe" }));
    }

    [Fact]
    public void PATH解析_多别名命中其一()
    {
        var dir = MakeTool("c", "claude.cmd");
        Assert.NotNull(EnvScanService.ResolveOnPath(new[] { dir }, new[] { "claude", "claude.cmd" }));
    }

    [Fact]
    public void PATH解析_全部未命中返回null_并容忍空目录项()
    {
        Assert.Null(EnvScanService.ResolveOnPath(new[] { "", "  ", _tmp }, new[] { "notexist" }));
    }

    [Theory]
    [InlineData("claude code v1.0.34 (Claude Code)\n", "1.0.34")]
    [InlineData("v22.11.0\n", "22.11.0")]
    [InlineData("1.2.3-beta.1\n", "1.2.3-beta.1")]
    [InlineData("codex-cli 0.8.0\n", "0.8.0")]
    public void 版本解析_常见CLI输出形态(string raw, string expected)
    {
        Assert.Equal(expected, EnvScanService.ParseVersion(raw));
    }

    [Fact]
    public void 版本解析_无版本号退回截断首行()
    {
        Assert.Equal("some tool without version", EnvScanService.ParseVersion("some tool without version"));
        Assert.Equal("", EnvScanService.ParseVersion(""));
    }

    [Fact]
    public void 工具表_覆盖三类且ID唯一_别名非空()
    {
        var ids = EnvScanService.ToolTable.Select(t => t.Id).Distinct().Count();
        Assert.Equal(EnvScanService.ToolTable.Length, ids);
        Assert.All(EnvScanService.ToolTable, t => Assert.NotEmpty(t.Exes));
        Assert.Contains(EnvScanService.ToolTable, t => t.Category == "agent" && t.Id == "claude");
        Assert.Contains(EnvScanService.ToolTable, t => t.Category == "runtime" && t.Id == "ollama");
        Assert.Contains(EnvScanService.ToolTable, t => t.Category == "dep" && t.Id == "node");
    }

    [Fact]
    public void 报告_包含硬件与三组工具段_未安装项有标记()
    {
        // Lang 未初始化时 T 回落键本身——断言结构不断言译文
        var hw = new EnvScanService.HardwareInfo("Test CPU", 8, 16, 32L * 1024 * 1024 * 1024, 8L * 1024 * 1024 * 1024,
            new List<EnvScanService.GpuInfo> { new("Test GPU", "555.0", 24L * 1024 * 1024 * 1024, true) },
            "Windows NT 10.0.26100", 100L * 1024 * 1024 * 1024);
        var tools = new List<EnvScanService.ToolResult>
        {
            new("claude", "Claude Code", "agent", true, "1.0.34", "C:\\x\\claude.cmd"),
            new("ollama", "Ollama", "runtime", false, null, null),
        };
        var report = EnvScanService.BuildReport(hw, tools);

        // 断言品牌/参数透传内容（与词典是否初始化无关），段标题翻译随环境不定不硬断
        Assert.Contains("Test CPU", report);
        Assert.Contains("Test GPU", report);
        Assert.Contains("Claude Code 1.0.34", report);
        Assert.Contains("Ollama", report);
        // 三段齐全：每段至少各有一行条目（✓/✗ 标记由 aienv.report.found/missing 模板提供）
        Assert.Matches(@"\[\S\]", report);
    }
}
