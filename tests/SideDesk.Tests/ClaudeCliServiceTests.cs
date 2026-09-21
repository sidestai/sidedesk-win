using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// ClaudeCliService 单测（#63 P2）：stream-json 事件流解析纯函数——
/// init/assistant(tool_use|text)/result(success|error) 各形态 + 噪声行容忍。
/// 真实 CLI 下发为手工冒烟（验收标准另列），不在单测拉起 claude 进程。
/// </summary>
public class ClaudeCliServiceTests
{
    [Fact]
    public void 解析_init事件_映射started()
    {
        var ev = ClaudeCliService.ParseStreamLine(
            """{"type":"system","subtype":"init","session_id":"x","tools":["Bash"]}""");
        Assert.NotNull(ev);
        Assert.Equal("started", ev!.Kind);
    }

    [Fact]
    public void 解析_assistant工具调用_映射tool且带名()
    {
        var ev = ClaudeCliService.ParseStreamLine(
            """{"type":"assistant","message":{"content":[{"type":"tool_use","id":"t1","name":"Bash","input":{"command":"dir"}}]}}""");
        Assert.NotNull(ev);
        Assert.Equal("tool", ev!.Kind);
        Assert.Equal("Bash", ev.Tool);
    }

    [Fact]
    public void 解析_assistant文本_映射thinking且截断长文()
    {
        var longText = new string('字', 200);
        var line = "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"" + longText + "\"}]}}";
        var ev = ClaudeCliService.ParseStreamLine(line);
        Assert.NotNull(ev);
        Assert.Equal("thinking", ev!.Kind);
        Assert.True(ev.Summary.Length <= 81, "长文本应截断到 80 字 + 省略号");
        Assert.EndsWith("…", ev.Summary);
    }

    [Fact]
    public void 解析_result成功_映射done带秒数与轮次()
    {
        var ev = ClaudeCliService.ParseStreamLine(
            """{"type":"result","subtype":"success","result":"已完成修复","duration_ms":12345,"num_turns":4}""");
        Assert.NotNull(ev);
        Assert.Equal("done", ev!.Kind);
        Assert.Equal("已完成修复", ev.Summary);
        Assert.Equal(12.3, ev.Seconds);
        Assert.Equal(4, ev.Turns);
    }

    [Fact]
    public void 解析_result执行错误_映射failed()
    {
        var ev = ClaudeCliService.ParseStreamLine(
            """{"type":"result","subtype":"error_during_execution","result":"boom","duration_ms":500}""");
        Assert.NotNull(ev);
        Assert.Equal("failed", ev!.Kind);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("npm warn deprecated something")]
    [InlineData("""{"type":"stream_event"}""")]            // 未细分的子事件：不产出
    [InlineData("""[1,2,3]""")]                            // 非 JSON 对象
    public void 解析_噪声行返回null(string line)
    {
        Assert.Null(ClaudeCliService.ParseStreamLine(line));
    }
}
