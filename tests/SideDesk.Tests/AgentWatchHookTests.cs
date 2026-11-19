using System;
using System.IO;
using System.Threading;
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

    /// <summary>模拟 #892 之前版本写下的存量配置：旧全清单（含 PreToolUse/PostToolUse）标记条目 + 用户既有 hook + 密钥。</summary>
    private static string SeedStaleSettings(string dir)
    {
        JObject Marked() => new()
        {
            ["hooks"] = new JArray { new JObject { ["type"] = "http", ["url"] = "http://127.0.0.1:19195/agent-event?platform=test-platform", ["name"] = "sidedesk-agent-watch", ["async"] = true, ["timeout"] = 5 } }
        };
        var hooks = new JObject();
        foreach (var ev in new[] { "UserPromptSubmit", "Stop", "SessionStart", "SessionEnd", "QueryEnd", "PreToolUse", "PostToolUse" })
            hooks[ev] = new JArray { Marked() };
        // 用户既有、不带标记的 hook 混在 Stop 里，对齐后必须仍在
        ((JArray)hooks["Stop"]!).Add(new JObject { ["hooks"] = new JArray { new JObject { ["type"] = "command", ["command"] = "user-own-hook" } } });
        var settings = new JObject
        {
            ["env"] = new JObject { ["ANTHROPIC_AUTH_TOKEN"] = Secret },
            ["hooks"] = hooks,
        };
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, settings.ToString(Newtonsoft.Json.Formatting.Indented));
        return path;
    }

    [Fact]
    public void 存量Hook含已移除事件_对齐清掉_保留密钥与用户hook()
    {
        var dir = Directory.CreateTempSubdirectory("agent-hook-test-");
        try
        {
            var path = SeedStaleSettings(dir.FullName);
            var platform = new TempPlatform(dir.FullName);
            Assert.True(platform.HookInstalled);          // 存量已安装（有标记）

            Assert.True(platform.SyncHookEvents());       // 发生对齐写盘

            var after = JObject.Parse(File.ReadAllText(path));
            Assert.Null(after["hooks"]?["PreToolUse"]);   // 已移除事件的残留标记被清（#899）
            Assert.Null(after["hooks"]?["PostToolUse"]);
            foreach (var ev in new[] { "UserPromptSubmit", "Stop", "SessionStart", "SessionEnd", "QueryEnd" })
                Assert.NotNull(after["hooks"]?[ev]);      // 当前订阅仍在
            Assert.Contains("user-own-hook", after["hooks"]?["Stop"]?.ToString() ?? "");
            Assert.Equal(Secret, after["env"]?["ANTHROPIC_AUTH_TOKEN"]?.Value<string>());
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void 对齐幂等_二次调用无变化不写盘()
    {
        var dir = Directory.CreateTempSubdirectory("agent-hook-test-");
        try
        {
            var path = SeedStaleSettings(dir.FullName);
            var platform = new TempPlatform(dir.FullName);
            Assert.True(platform.SyncHookEvents());
            var once = File.ReadAllText(path);
            var writeTime = File.GetLastWriteTimeUtc(path);

            Assert.False(platform.SyncHookEvents());      // 已对齐 → 不再写盘
            Assert.Equal(once, File.ReadAllText(path));
            Assert.Equal(writeTime, File.GetLastWriteTimeUtc(path));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void 未安装Hook_对齐不动配置_不自动安装()
    {
        var dir = Directory.CreateTempSubdirectory("agent-hook-test-");
        try
        {
            var path = SeedSettings(dir.FullName);        // 无本工具标记
            var platform = new TempPlatform(dir.FullName);
            var before = File.ReadAllText(path);

            Assert.False(platform.SyncHookEvents());
            Assert.Equal(before, File.ReadAllText(path));
            Assert.False(platform.HookInstalled);         // 绝不自动安装
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void 收到hook推送_后台一次性对齐存量Hook()
    {
        var dir = Directory.CreateTempSubdirectory("agent-hook-test-");
        try
        {
            var path = SeedStaleSettings(dir.FullName);
            var platform = new TempPlatform(dir.FullName);
            var service = new AgentWatchService(new[] { platform });

            service.ApplyHookEvent("test-platform", "s1", "PreToolUse");   // 触发一次性后台对齐

            var deadline = DateTime.UtcNow.AddSeconds(5);
            var pruned = false;
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    var hooks = JObject.Parse(File.ReadAllText(path))["hooks"];
                    if (hooks?["PreToolUse"] == null) { pruned = true; break; }
                }
                catch (IOException) { /* 后台正在写盘，下一轮再读 */ }
                Thread.Sleep(50);
            }
            Assert.True(pruned, "存量 PreToolUse 未在 5s 内被后台对齐清除");
        }
        finally { dir.Delete(recursive: true); }
    }
}