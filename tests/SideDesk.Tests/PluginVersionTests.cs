using SideDesk.Services.Plugins;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// PluginVersion 宽松语义化版本比较测试：等值、主/次/修版本、缺段、脏数据、预发布后缀、null。
/// </summary>
public class PluginVersionTests
{
    [Theory]
    [InlineData("1.0.0", "1.0.0", 0)]
    [InlineData("1.2.3", "1.2.3", 0)]
    [InlineData("1.2.3", "1.2.4", -1)]
    [InlineData("1.2.4", "1.2.3", 1)]
    [InlineData("2.0.0", "1.9.9", 1)]
    [InlineData("1.9", "1.10", -1)]
    [InlineData("1.10", "1.9", 1)]
    [InlineData("1.2.3", "1.2.3.0", 0)]   // 缺段=0
    [InlineData("1.2", "1.2.0", 0)]
    [InlineData("1", "1.0.0", 0)]
    [InlineData("0.0.1", "0.0.0", 1)]
    public void Compare_数字版本_正确(string a, string b, int expected)
    {
        Assert.Equal(expected, PluginVersion.Compare(a, b));
    }

    [Theory]
    [InlineData("1.2.3-beta", "1.2.3", 0)]    // 预发布后缀忽略
    [InlineData("1.2.3+build", "1.2.3", 0)]   // 构建后缀忽略
    [InlineData("2.0.0-rc1", "1.9.9", 1)]
    public void Compare_后缀忽略(string a, string b, int expected)
    {
        Assert.Equal(expected, PluginVersion.Compare(a, b));
    }

    [Theory]
    [InlineData(null, "1.0.0", -1)]
    [InlineData("", "1.0.0", -1)]
    [InlineData("1.0.0", null, 1)]
    [InlineData(null, null, 0)]
    [InlineData(null, "", 0)]
    public void Compare_Null与空_视为最低(string? a, string? b, int expected)
    {
        Assert.Equal(expected, PluginVersion.Compare(a, b));
    }

    [Theory]
    [InlineData("abc", "0.0.0", 0)]
    [InlineData("abc", "1.0.0", -1)]
    [InlineData("1.x.y", "1.0.0", 0)]
    public void Compare_脏数据_按零处理(string a, string b, int expected)
    {
        Assert.Equal(expected, PluginVersion.Compare(a, b));
    }

    [Theory]
    [InlineData("1.1.0", "1.0.0", true)]
    [InlineData("1.0.0", "1.0.0", false)]
    [InlineData("1.0.0", "1.1.0", false)]
    [InlineData("2.0.0", "1.9.9", true)]
    public void IsNewer_正确(string candidate, string current, bool expected)
    {
        Assert.Equal(expected, PluginVersion.IsNewer(candidate, current));
    }
}
