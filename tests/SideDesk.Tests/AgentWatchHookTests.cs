using System;
using System.IO;
using Newtonsoft.Json.Linq;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// AGENT 卡 Hook 安装/卸载的**配置保全**守卫（#877）。用户的产品 settings.json 里可能存有
/// 敏感凭证（如 Claude 的 env.ANTHROPIC_AUTH_TOKEN）与既有 hooks——安装/卸载本工具 Hook 必须
/// **只合并/移除带标记的 hooks 条目，保留其余全部键，绝不覆盖或损坏原配置**。
/// 用临时配置目录的测试平台隔离，绝不触碰真实 ~/.claude 或 ~/.qoder-cn。
/// </summary>
public sealed class AgentWatchHookTests
{
    /// <summary>把配置目录指向临时目录的测试平台（其余行为与真实平台一致）。</summary>
    private sealed class TempPlatform : AgentPlatform
    {
        private readonly string _dir;
        public TempPlatform(string dir) => _dir = dir;
        public override string Id => "test-platform";
        public override string DisplayName => "Test Platform";
        protected override string ConfigDir => _dir;
        protected override JObject BuildHandler(string url) => new()
        {
            ["type"] = "http",
            ["url"] = url,
            ["name"] = Marker,
            ["async"] = true,
            ["timeout"] = 5
        };
    }

    private const string Secret = "sk-test-secret-token-DO-NOT-ECHO";

    private static string SeedSettings(string dir)
    {
        var settings = new JObject
        {
            ["env"] = new JObject { ["ANTHROPIC_AUTH_TOKEN"] = Secret, ["OTHER"] = "keep-me" },
            ["permissions"] = new JObject { ["allow"] = new JArray("Bash") },
            // 用户既有的、不带本工具标记的 hook——卸载后必须仍在
            ["hooks"] = new JObject
            {
                ["Stop"] = new JArray
                {
                    new JObject { ["hooks"] = new JArray { new JObject { ["type"] = "command", ["command"] = "user-own-hook" } } }
                }
            }
        };
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, settings.ToString(Newtonsoft.Json.Formatting.Indented));
        return path;
    }

    [Fact]
    public void 安装Hook_保留密钥与既有配置_只追加带标记条目()
    {
        var dir = Directory.CreateTempSubdirectory("agent-hook-test-");
        try
        {
            var path = SeedSettings(dir.FullName);
            var platform = new TempPlatform(dir.FullName);

            Assert.True(platform.InstallHook());

            var after = JObject.Parse(File.ReadAllText(path));
            // 敏感凭证与其余键原样保留（绝不被覆盖）
            Assert.Equal(Secret, after["env"]?["ANTHROPIC_AUTH_TOKEN"]?.Value<string>());
            Assert.Equal("keep-me", after["env"]?["OTHER"]?.Value<string>());
            Assert.Equal("Bash", after["permissions"]?["allow"]?[0]?.Value<string>());
            // 用户既有 hook 仍在
            Assert.Contains("user-own-hook", after["hooks"]?["Stop"]?.ToString() ?? "");
            // 本工具标记条目已写入
            Assert.True(platform.HookInstalled);
            Assert.Contains("sidedesk-agent-watch", after["hooks"]?.ToString() ?? "");
            // 写前备份了原文件
            Assert.True(File.Exists(path + ".sidedesk-bak"));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void 卸载Hook_只移除带标记条目_保留密钥与用户既有hook()
    {
        var dir = Directory.CreateTempSubdirectory("agent-hook-test-");
        try
        {
            var path = SeedSettings(dir.FullName);
            var platform = new TempPlatform(dir.FullName);
            Assert.True(platform.InstallHook());

            Assert.True(platform.UninstallHook());

            var after = JObject.Parse(File.ReadAllText(path));
            Assert.Equal(Secret, after["env"]?["ANTHROPIC_AUTH_TOKEN"]?.Value<string>());
            Assert.Equal("keep-me", after["env"]?["OTHER"]?.Value<string>());
            // 用户既有 hook 保留，本工具标记条目清除
            Assert.Contains("user-own-hook", after["hooks"]?["Stop"]?.ToString() ?? "");
            Assert.DoesNotContain("sidedesk-agent-watch", after["hooks"]?.ToString() ?? "");
            Assert.False(platform.HookInstalled);
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void 原配置非法JSON_安装中止_原文件分毫不动()
    {
        var dir = Directory.CreateTempSubdirectory("agent-hook-test-");
        try
        {
            var path = Path.Combine(dir.FullName, "settings.json");
            const string broken = "{ this is not valid json // 含注释";
            File.WriteAllText(path, broken);
            var platform = new TempPlatform(dir.FullName);

            Assert.False(platform.InstallHook());
            // 绝不损坏原文件
            Assert.Equal(broken, File.ReadAllText(path));
            Assert.False(platform.HookInstalled);
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void 默认清单安装_只订阅生命周期事件_不含工具级事件()
    {
        var dir = Directory.CreateTempSubdirectory("agent-hook-test-");
        try
        {
            var path = Path.Combine(dir.FullName, "settings.json");
            var platform = new TempPlatform(dir.FullName);   // 继承 DefaultHookEvents

            Assert.True(platform.InstallHook());

            var hooks = JObject.Parse(File.ReadAllText(path))["hooks"]!;
            // 工具级事件不再订阅（#891）：每次工具调用都推送只会冗余重申运行态 + 刷屏
            Assert.Null(hooks["PreToolUse"]);
            Assert.Null(hooks["PostToolUse"]);
            // 生命周期事件仍在：活动类→运行中，收尾类→已完成
            foreach (var ev in new[] { "UserPromptSubmit", "Stop", "SessionStart", "SessionEnd", "QueryEnd" })
                Assert.NotNull(hooks[ev]);
        }
        finally { dir.Delete(recursive: true); }
    }
}