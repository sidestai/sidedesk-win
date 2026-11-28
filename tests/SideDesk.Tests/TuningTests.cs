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
          "router": { "actionPattern": "修复|实现", "taskPrefixes": ["任务 ", "任务:", "任务："] },
          "voice": {
            "ns": { "enabled": false, "maxAttenuationDb": 9.0 },
            "stream": { "decodeIntervalMs": 400 },
            "polish": { "interjections": ["呃", "嗯"] }
          }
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

    // ---------- 嵌套 section（点号路径）----------

    /// <summary>
    /// **回归守卫**：`voice.*` 这一族调用点此前**一律读不到**，全部退回代码 fallback。
    /// <para>
    /// 老实现是 `Root()[section][key]` —— 只认"顶层平铺的 section + 直接子键"。
    /// 而 `voice` 段嵌套深了一层，于是**两种调用约定各差一步**：
    /// <c>("voice.ns", "enabled")</c> 找不到顶层键 `voice.ns`，
    /// <c>("voice", "ns.enabled")</c> 又不会把 `ns.enabled` 当路径拆开。
    /// 结果 27 处 voice.* 读的全是代码 fallback，tuning.json 里的 voice 段是死配置。
    /// 当时那版值与 fallback 逐一相同，所以没有任何测试或症状暴露它。
    /// </para>
    /// <para>
    /// 这条测试同时钉住**两种写法都能取到同一个值** —— 调用点两种都有，
    /// 只支持一种的话，总有一半仍然是死配置。
    /// </para>
    /// </summary>
    [Fact]
    public void 嵌套section_两种调用约定都取得到()
    {
        // (section 带点, key 平铺) —— SpeechNoiseSuppressor / SpeechVad / MicGainNormalizer 的写法
        Assert.False(Tuning.Bool("voice.ns", "enabled", true));
        Assert.Equal(9.0, Tuning.Number("voice.ns", "maxAttenuationDb", 12.0), 3);

        // (section 平铺, key 带点) —— VoicePartialWindow / SpeechPolishOptions 的写法
        Assert.False(Tuning.Bool("voice", "ns.enabled", true));
        Assert.Equal(9.0, Tuning.Number("voice", "ns.maxAttenuationDb", 12.0), 3);
        Assert.Equal(400, Tuning.Int("voice", "stream.decodeIntervalMs", 9999));

        // 数组也走同一条路径
        Assert.Equal(new[] { "呃", "嗯" }, Tuning.Strings("voice.polish", "interjections", new[] { "<fallback>" }));
    }

    /// <summary>
    /// 嵌套**取不到**时仍然回退默认（且不抛）：路径穿过一个标量、或键根本不存在。
    /// 这条与原"缺失或类型不符_回退默认值"是同一族，只是补上嵌套的走法。
    /// </summary>
    [Fact]
    public void 嵌套取不到_回退而不是抛()
    {
        Assert.Equal(19701, Tuning.Int("voice.ns", "noSuchKey", 19701));
        Assert.Equal(19701, Tuning.Int("voice", "ns.no.such.path", 19701));
        Assert.Equal(19701, Tuning.Int("voice.ns.enabled", "deeper", 19701));  // 路径穿过布尔
        Assert.Equal(19701, Tuning.Int("no.such.section", "x", 19701));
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
