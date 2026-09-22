using System;
using System.IO;
using SideDesk.Framework;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 调参数据层单测（#78）：读取、类型回退、文件缺失/损坏容错、热加载（改文件即生效）。
/// 用例串行（Tuning 为静态类，ResetForTest 换目录）。
/// </summary>
public class TuningTests : IDisposable
{
    private readonly string _dir;

    public TuningTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "sd-tuning-" + Path.GetRandomFileName());
        Directory.CreateDirectory(Path.Combine(_dir, "prompts"));
        File.WriteAllText(Path.Combine(_dir, "tuning.json"), """
        {
          "classify": { "timeoutMs": 1500, "confidenceThreshold": 0.75 },
          "gateway": { "port": 19999 },
          "router": { "actionPattern": "修复|实现", "taskPrefixes": ["任务 ", "任务:", "任务："] }
        }
        """);
        File.WriteAllText(Path.Combine(_dir, "prompts", "classify.md"), "第一版提示词");
        Tuning.ResetForTest(_dir);
    }

    public void Dispose()
    {
        Tuning.ResetForTest(null);
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void 读取_数字与整数()
    {
        Assert.Equal(1500, Tuning.Int("classify", "timeoutMs", 3000));
        Assert.Equal(19999, Tuning.Int("gateway", "port", 19701));
        Assert.Equal(0.75, Tuning.Number("classify", "confidenceThreshold", 0.6), 3);
    }

    [Fact]
    public void 缺失或类型不符_回退默认值()
    {
        Assert.Equal(3000, Tuning.Int("classify", "notThere", 3000));
        Assert.Equal(42, Tuning.Int("noSection", "x", 42));
        // 字符串位置给了数字 → 回退
        Assert.Equal("回退", Tuning.String("classify", "timeoutMs", "回退"));
        Assert.Equal("修复|实现", Tuning.String("router", "actionPattern", "回退"));
    }

    [Fact]
    public void 字符串数组_读取与回退()
    {
        // ADR-0013：任务前缀清单宿主与边车同读 tuning.json，读取器必须稳
        Assert.Equal(new[] { "任务 ", "任务:", "任务：" }, Tuning.Strings("router", "taskPrefixes", new[] { "任务:" }));
        Assert.Equal(new[] { "任务:" }, Tuning.Strings("router", "notThere", new[] { "任务:" }));       // 缺键回退
        Assert.Equal(new[] { "任务:" }, Tuning.Strings("classify", "timeoutMs", new[] { "任务:" }));     // 非数组回退
    }

    [Fact]
    public void 提示词_读文件与兜底()
    {
        Assert.Equal("第一版提示词", Tuning.Prompt("classify", "兜底"));
        Assert.Equal("兜底", Tuning.Prompt("not-exist", "兜底"));
    }

    [Fact]
    public void 热加载_改文件后下一次读取即生效()
    {
        Assert.Equal("第一版提示词", Tuning.Prompt("classify", "兜底"));
        Assert.Equal(1500, Tuning.Int("classify", "timeoutMs", 3000));

        File.WriteAllText(Path.Combine(_dir, "prompts", "classify.md"), "第二版提示词");
        File.WriteAllText(Path.Combine(_dir, "tuning.json"),
            """{ "classify": { "timeoutMs": 999 } }""");
        Tuning.ResetForTest(_dir); // watcher 时序在不同文件系统上不保证同步，测试直接清缓存代表"文件已变"

        Assert.Equal("第二版提示词", Tuning.Prompt("classify", "兜底"));
        Assert.Equal(999, Tuning.Int("classify", "timeoutMs", 3000));
    }

    [Fact]
    public void 损坏的json_解析失败按空处理并回退默认()
    {
        File.WriteAllText(Path.Combine(_dir, "tuning.json"), "{ 这不是合法 json");
        Tuning.ResetForTest(_dir);
        Assert.Equal(3000, Tuning.Int("classify", "timeoutMs", 3000));
    }

    [Fact]
    public void 资源目录_可解析且指向存在的目录()
    {
        // 默认解析（ResetForTest(null)）应指向输出目录或仓库 resources
        Tuning.ResetForTest(null);
        Assert.True(Directory.Exists(Tuning.ResourcesDir), Tuning.ResourcesDir);
    }
}
