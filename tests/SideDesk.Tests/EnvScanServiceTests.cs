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
    public void 工具表_四家国产工具齐备且带GUI探测定义()
    {
        foreach (var id in new[] { "qoder", "workbuddy", "doubao", "trae" })
        {
            var def = EnvScanService.ToolTable.FirstOrDefault(t => t.Id == id);
            Assert.NotNull(def);
            Assert.Equal("agent", def!.Category);
            Assert.True(def.HasGuiProbe, $"{id} 必须带 GUI 探测定义（关键词或已知路径）");
        }
        // claude 等纯 CLI 工具无 GUI 探测定义
        Assert.False(EnvScanService.ToolTable.First(t => t.Id == "claude").HasGuiProbe);
    }

    [Fact]
    public void GUI关键词匹配_忽略大小写且命中任一关键词()
    {
        var names = new List<string> { "Trae", "Qoder (AI IDE)", "Some Other App" };
        Assert.True(EnvScanService.MatchesGuiKeyword(names, new[] { "Trae" }));
        Assert.True(EnvScanService.MatchesGuiKeyword(names, new[] { "trae" }));
        Assert.False(EnvScanService.MatchesGuiKeyword(names, new[] { "vscode" }));
        // 空关键词/空列表不误报
        Assert.False(EnvScanService.MatchesGuiKeyword(names, Array.Empty<string>()));
        Assert.False(EnvScanService.MatchesGuiKeyword(new List<string>(), new[] { "Trae" }));
        // 空显示名不参与匹配（不抛异常）
        Assert.False(EnvScanService.MatchesGuiKeyword(new List<string> { "" }, new[] { "Trae" }));
    }

    [Fact]
    public void GUI状态片段_按探测结果生成_无探测为null()
    {
        Assert.Equal("GUI ✓", new EnvScanService.ToolResult("qoder", "Qoder", "agent", true, null, null, true).GuiFragment);
        Assert.Equal("GUI ✗", new EnvScanService.ToolResult("qoder", "Qoder", "agent", false, null, null, false).GuiFragment);
        Assert.Null(new EnvScanService.ToolResult("claude", "Claude Code", "agent", true, null, null).GuiFragment);
    }

    [Fact]
    public void 报告_包含硬件与三组工具段_未安装项有标记()
    {
        // 哑翻译器直调 Core：摆脱 Lang 全局字典是否初始化的测试顺序竞态（CI 教训 2026-09-21：
        // 测试进程 Lang 未初始化时 T 回落键本身且 TF 不带参数，本地过 CI 挂）
        string T(string k) => k;
        string TF(string k, object?[] args) => $"{k}[{string.Join("|", args)}]";

        var hw = new EnvScanService.HardwareInfo("Test CPU", 8, 16, 32L * 1024 * 1024 * 1024, 8L * 1024 * 1024 * 1024,
            new List<EnvScanService.GpuInfo> { new("Test GPU", "555.0", 24L * 1024 * 1024 * 1024, true) },
            "Windows NT 10.0.26100", 100L * 1024 * 1024 * 1024);
        var tools = new List<EnvScanService.ToolResult>
        {
            new("claude", "Claude Code", "agent", true, "1.0.34", "C:\\x\\claude.cmd"),
            new("doubao", "豆包", "agent", false, null, null, false),
            new("ollama", "Ollama", "runtime", false, null, null),
        };
        var report = EnvScanService.BuildReportCore(hw, tools, T, TF);

        // 硬件行参数透传
        Assert.Contains("aienv.report.cpu[Test CPU|8|16]", report);
        Assert.Contains("aienv.report.gpu[Test GPU|24.0 GB|555.0]", report);
        // 工具行：纯 CLI found / 带 GUI 探测 missing（GUI 片段入参）/ 纯 missing
        Assert.Contains("aienv.report.found[Claude Code|1.0.34]", report);
        Assert.Contains("aienv.report.missingGui[豆包|GUI ✗]", report);
        Assert.Contains("aienv.report.missing[Ollama]", report);
        // 三段标题齐全
        Assert.Contains("aienv.report.sectionAgent", report);
        Assert.Contains("aienv.report.sectionRuntime", report);
        Assert.Contains("aienv.report.sectionDep", report);
    }
}
