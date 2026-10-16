using System;
using System.IO;
using System.Text.Json;
using SideDesk.TestKit;
using Xunit;

namespace SideDesk.IntegrationTests;

/// <summary>
/// 守卫 xunit.runner.json 不再静默失效。
///
/// 起因（2026-10-16 实测）：tests/SideDesk.IntegrationTests/xunit.runner.json 长期存在，
/// 但**从未进过输出目录**——csproj 没有为它写 CopyToOutputDirectory，而默认 glob 不会带上，
/// xunit.runner.visualstudio 只在测试程序集旁边找它。结果是「有一份配置、一份都不生效」：
/// 里面的 parallelizeTestCollections: false 是死重（真正关并行的是
/// IntegrationAssemblyInfo.cs 的 CollectionBehavior 特性），改配置也不会有任何反应。
///
/// 这类缺陷编译照过、CI 照绿，只有专门看 bin/ 才发现——正是 check-wiring 立门禁防的那类。
/// 这里用测试自守卫：断言「项目源里的 xunit.runner.json 一定出现在测试程序集旁」。
/// </summary>
[Trait("Category", "Integration")]
public class XunitRunnerConfigTests
{
    [Fact]
    public void xunit_runner_json_必须真的进输出目录()
    {
        var outDir = AppContext.BaseDirectory;

        // 项目源位置：上溯找 csproj（与输出目录同名工程）
        var root = ProcessHost.FindRepoRoot();
        var projectDir = Path.Combine(root, "tests", "SideDesk.IntegrationTests");
        var sourceConfig = Path.Combine(projectDir, "xunit.runner.json");
        Assert.True(File.Exists(sourceConfig), $"项目源缺 xunit.runner.json：{sourceConfig}");

        // 核心断言：它必须在测试程序集旁边（xunit.runner.visualstudio 的查找位置）
        var copied = Path.Combine(outDir, "xunit.runner.json");
        Assert.True(File.Exists(copied),
            "xunit.runner.json 没进输出目录——配置会**静默失效**（xunit.runner.visualstudio 只在测试程序集旁找它）。" +
            "修法：在 csproj 里加 <None Include=\"xunit.runner.json\" CopyToOutputDirectory=\"PreserveNewest\" />");

        // 顺带确认内容没被行尾转换/编码弄坏（曾有 .gitattributes 缺 -text 的同类坑）
        using var doc = JsonDocument.Parse(File.ReadAllText(copied));
        Assert.True(doc.RootElement.TryGetProperty("parallelizeTestCollections", out var par),
            "xunit.runner.json 缺 parallelizeTestCollections 声明");
        Assert.False(par.GetBoolean(), "集成档要求关闭测试集合并行（与 IntegrationAssemblyInfo 的特性一致）");
    }
}
