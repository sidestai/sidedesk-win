using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// JSON 数据驱动平台清单守卫（#877）：随包+用户覆盖按 id 合并、handler 模板 {url} 替换并强制标记、
/// 安装/卸载只动 hooks 且保全密钥与外来 hook（绝不覆盖或回显）、~ 展开；
/// 以及 WorkBuddy 异构转录解析（ai-title 取标题、assistant+completed 判已完成、incomplete/工具调用判运行中）。
/// 全部用临时目录与合成清单隔离，不触碰真实平台配置。
/// </summary>
public sealed class AgentPlatformCatalogTests
{
    private static string DescriptorJson(string id, string configDir, bool hookSupported, string scanFormat,
        JObject? handler = null, string? hookConfigDir = null, string[]? hookEvents = null)
    {
        var o = new JObject
        {
            ["id"] = id,
            ["displayName"] = id,
            ["configDir"] = configDir,
            ["hookSupported"] = hookSupported,
            ["scanFormat"] = scanFormat
        };
        if (handler != null) o["handler"] = handler;
        if (hookConfigDir != null) o["hookConfigDir"] = hookConfigDir;
        if (hookEvents != null) o["hookEvents"] = new JArray(hookEvents);
        return new JObject { ["platforms"] = new JArray { o } }.ToString();
    }

    private static AgentPlatform Platform(string id, string configDir, bool hookSupported, string scanFormat,
        JObject? handler = null, string? hookConfigDir = null, string[]? hookEvents = null)
        => AgentPlatformCatalog.FromJson(DescriptorJson(id, configDir, hookSupported, scanFormat, handler, hookConfigDir, hookEvents))[0];

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sidedesk-agent-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void 用户覆盖_同id替换且新增追加_保持顺序()
    {
        var bundled = new JObject
        {
            ["platforms"] = new JArray
            {
                new JObject { ["id"] = "qoder-cn", ["displayName"] = "Qoder CN", ["configDir"] = "~/.qoder-cn" },
                new JObject { ["id"] = "claude", ["displayName"] = "Claude Code", ["configDir"] = "~/.claude" }
            }
        }.ToString();
        var user = new JObject
        {
            ["platforms"] = new JArray
            {
                new JObject { ["id"] = "claude", ["displayName"] = "Claude 覆盖名", ["configDir"] = "~/.claude" },
                new JObject { ["id"] = "workbuddy", ["displayName"] = "WorkBuddy", ["configDir"] = "~/.workbuddy" }
            }
        }.ToString();

        var platforms = AgentPlatformCatalog.FromJson(bundled, user);
        Assert.Equal(new[] { "qoder-cn", "claude", "workbuddy" }, platforms.Select(p => p.Id).ToArray());
        Assert.Equal("Claude 覆盖名", platforms[1].DisplayName);
    }

    [Fact]
    public void 非法清单_降级为空不抛()
    {
        Assert.Empty(AgentPlatformCatalog.FromJson("{ not json"));
        Assert.Empty(AgentPlatformCatalog.FromJson("{\"platforms\":[{\"displayName\":\"缺id\"}]}"));
    }

    [Fact]
    public void 安装http型hook_替换url强制标记_保全密钥与其余键并备份()
    {
        var dir = TempDir();
        try
        {
            var settingsPath = Path.Combine(dir, "settings.json");
            File.WriteAllText(settingsPath, "{\"apiKey\":\"DUMMY-SECRET\",\"theme\":\"dark\"}");
            var handler = new JObject { ["type"] = "http", ["url"] = "{url}", ["async"] = true };
            var p = Platform("test-plat", dir, true, "none", handler);

            Assert.True(p.InstallHook());

            var saved = JObject.Parse(File.ReadAllText(settingsPath));
            Assert.Equal("DUMMY-SECRET", saved.Value<string>("apiKey"));   // 密钥保全，绝不覆盖
            Assert.Equal("dark", saved.Value<string>("theme"));            // 其余键保全
            Assert.True(File.Exists(settingsPath + ".sidedesk-bak"));      // 写前备份

            var h = saved["hooks"]!["UserPromptSubmit"]![0]!["hooks"]![0]!;
            Assert.Equal("http", h.Value<string>("type"));
            Assert.Equal("sidedesk-agent-watch", h.Value<string>("name")); // 强制标记
            var url = h.Value<string>("url")!;
            Assert.DoesNotContain("{url}", url);                           // 占位已替换
            Assert.Contains("127.0.0.1", url);
            Assert.Contains("platform=test-plat", url);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void 安装command型hook_curl串内替换url()
    {
        var dir = TempDir();
        try
        {
            var handler = new JObject
            {
                ["type"] = "command",
                ["command"] = "curl -s -X POST --data-binary @- {url}"
            };
            var p = Platform("test-plat", dir, true, "none", handler);
            Assert.True(p.InstallHook());

            var saved = JObject.Parse(File.ReadAllText(Path.Combine(dir, "settings.json")));
            var cmd = saved["hooks"]!["Stop"]![0]!["hooks"]![0]!.Value<string>("command")!;
            Assert.DoesNotContain("{url}", cmd);
            Assert.Contains("platform=test-plat", cmd);
            Assert.StartsWith("curl -s -X POST --data-binary @- http://127.0.0.1:", cmd);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void 卸载hook_只删本工具标记_保全密钥与外来hook()
    {
        var dir = TempDir();
        try
        {
            var settingsPath = Path.Combine(dir, "settings.json");
            File.WriteAllText(settingsPath,
                "{\"apiKey\":\"DUMMY-SECRET\",\"hooks\":{\"Stop\":[{\"hooks\":[{\"type\":\"http\",\"url\":\"http://foreign\",\"name\":\"other-tool\"}]}]}}");
            var handler = new JObject { ["type"] = "http", ["url"] = "{url}" };
            var p = Platform("test-plat", dir, true, "none", handler);

            Assert.True(p.InstallHook());
            Assert.True(p.HookInstalled);
            Assert.True(p.UninstallHook());
            Assert.False(p.HookInstalled);

            var saved = JObject.Parse(File.ReadAllText(settingsPath));
            Assert.Equal("DUMMY-SECRET", saved.Value<string>("apiKey"));
            var stop = saved["hooks"]!["Stop"]!;
            Assert.Single(stop);                                          // 外来 hook 保留
            Assert.Equal("other-tool", stop[0]!["hooks"]![0]!.Value<string>("name"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void 配置目录_波浪号展开为用户目录()
    {
        Assert.True(Platform("t", "~", false, "none").IsInstalled);        // ~ → 用户目录（必存在）
        Assert.False(Platform("t", "~/.sidedesk-nonexistent-" + Guid.NewGuid().ToString("N"), false, "none").IsInstalled);
    }

    // ===== hook 配置目录与扫描目录分离（WorkBuddy：扫 ~/.workbuddy、hook 写 ~/.codebuddy）=====

    [Fact]
    public void 独立hook目录_安装写hook目录不碰扫描目录_保全其余键()
    {
        var scanDir = TempDir();
        var hookDir = TempDir();
        try
        {
            var hookSettings = Path.Combine(hookDir, "settings.json");
            File.WriteAllText(hookSettings, "{\"enabledPlugins\":{\"x@y\":true},\"apiKey\":\"DUMMY-SECRET\"}");
            var handler = new JObject { ["type"] = "http", ["url"] = "{url}", ["async"] = true };
            var p = Platform("wb", scanDir, true, "workbuddy", handler, hookConfigDir: hookDir);

            Assert.True(p.InstallHook());

            var saved = JObject.Parse(File.ReadAllText(hookSettings));
            Assert.Equal("DUMMY-SECRET", saved.Value<string>("apiKey"));        // 凭证保全
            Assert.True(saved["enabledPlugins"]!["x@y"]!.Value<bool>());        // 其余键保全
            var h = saved["hooks"]!["Stop"]![0]!["hooks"]![0]!;
            Assert.Equal("http", h.Value<string>("type"));
            Assert.Contains("platform=wb", h.Value<string>("url"));
            Assert.True(p.HookInstalled);
            Assert.True(File.Exists(hookSettings + ".sidedesk-bak"));           // 写前备份
            Assert.False(File.Exists(Path.Combine(scanDir, "settings.json")));  // 扫描目录不被写
        }
        finally { Directory.Delete(scanDir, true); Directory.Delete(hookDir, true); }
    }

    [Fact]
    public void 独立hook目录_卸载只删标记_保全其余键与外来hook()
    {
        var scanDir = TempDir();
        var hookDir = TempDir();
        try
        {
            var hookSettings = Path.Combine(hookDir, "settings.json");
            File.WriteAllText(hookSettings,
                "{\"apiKey\":\"DUMMY-SECRET\",\"hooks\":{\"Stop\":[{\"hooks\":[{\"type\":\"http\",\"url\":\"http://foreign\",\"name\":\"other-tool\"}]}]}}");
            var handler = new JObject { ["type"] = "http", ["url"] = "{url}" };
            var p = Platform("wb", scanDir, true, "workbuddy", handler, hookConfigDir: hookDir);

            Assert.True(p.InstallHook());
            Assert.True(p.HookInstalled);
            Assert.True(p.UninstallHook());
            Assert.False(p.HookInstalled);

            var saved = JObject.Parse(File.ReadAllText(hookSettings));
            Assert.Equal("DUMMY-SECRET", saved.Value<string>("apiKey"));
            var stop = saved["hooks"]!["Stop"]!;
            Assert.Single(stop);                                               // 外来 hook 保留
            Assert.Equal("other-tool", stop[0]!["hooks"]![0]!.Value<string>("name"));
        }
        finally { Directory.Delete(scanDir, true); Directory.Delete(hookDir, true); }
    }

    [Fact]
    public void hook目录不存在_安装时自动创建()
    {
        var scanDir = TempDir();
        var hookDir = Path.Combine(Path.GetTempPath(), "sidedesk-agent-hookdir-" + Guid.NewGuid().ToString("N"));
        try
        {
            var handler = new JObject { ["type"] = "http", ["url"] = "{url}" };
            var p = Platform("wb", scanDir, true, "workbuddy", handler, hookConfigDir: hookDir);
            Assert.False(Directory.Exists(hookDir));

            Assert.True(p.InstallHook());                                      // SaveSettings 自动建目录

            Assert.True(Directory.Exists(hookDir));
            Assert.True(File.Exists(Path.Combine(hookDir, "settings.json")));
            Assert.True(p.HookInstalled);
        }
        finally { Directory.Delete(scanDir, true); if (Directory.Exists(hookDir)) Directory.Delete(hookDir, true); }
    }

    [Fact]
    public void hookConfigDir缺省_回退configDir()
    {
        var dir = TempDir();
        try
        {
            var handler = new JObject { ["type"] = "http", ["url"] = "{url}" };
            var p = Platform("t", dir, true, "none", handler);                 // 不传 hookConfigDir
            Assert.True(p.InstallHook());
            Assert.True(File.Exists(Path.Combine(dir, "settings.json")));      // 写回 configDir（向后兼容）
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void 自定义hookEvents_按清单注册_不含默认QueryEnd()
    {
        var dir = TempDir();
        try
        {
            var handler = new JObject { ["type"] = "http", ["url"] = "{url}" };
            var events = new[] { "UserPromptSubmit", "PreToolUse", "PostToolUse", "Stop", "SessionStart", "SessionEnd" };
            var p = Platform("wb", dir, true, "workbuddy", handler, hookEvents: events);
            Assert.True(p.InstallHook());

            var hooks = JObject.Parse(File.ReadAllText(Path.Combine(dir, "settings.json")))["hooks"]!;
            foreach (var ev in events) Assert.NotNull(hooks[ev]);
            Assert.Null(hooks["QueryEnd"]);                                    // CodeBuddy 无此事件，不注册
            Assert.Null(hooks["SubagentStop"]);
        }
        finally { Directory.Delete(dir, true); }
    }

    // ===== WorkBuddy 异构转录解析 =====

    private static string Line(JObject o) => o.ToString(Newtonsoft.Json.Formatting.None);

    private static JObject WbMessage(string role, string status, string cwd, string text)
    {
        var blockType = role == "user" ? "input_text" : "output_text";
        return new JObject
        {
            ["type"] = "message",
            ["role"] = role,
            ["status"] = status,
            ["cwd"] = cwd,
            ["content"] = new JArray { new JObject { ["type"] = blockType, ["text"] = text } }
        };
    }

    private static IReadOnlyList<AgentSession> ScanWorkBuddy(params string[] lines)
    {
        var root = TempDir();
        try
        {
            var projDir = Path.Combine(root, "projects", "c-proj-demo");
            Directory.CreateDirectory(projDir);
            File.WriteAllText(Path.Combine(projDir, "s1.jsonl"), string.Join("\n", lines));
            return JsonlSessionScanner.Scan(Path.Combine(root, "projects"), Array.Empty<string>(),
                "workbuddy", "WorkBuddy", TranscriptFormat.WorkBuddyJsonl);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void WorkBuddy_ai标题取标题_assistant完成判已完成()
    {
        var sessions = ScanWorkBuddy(
            Line(new JObject { ["type"] = "session-meta", ["sessionId"] = "s1" }),
            Line(WbMessage("user", "completed", "C:\\proj\\demo", "<system-reminder>忽略</system-reminder>")),
            Line(new JObject { ["type"] = "ai-title", ["aiTitle"] = "改造首页 landing page", ["cwd"] = "C:\\proj\\demo" }),
            Line(WbMessage("assistant", "completed", "C:\\proj\\demo", "已完成改造。")));

        var s = Assert.Single(sessions);
        Assert.Equal("改造首页 landing page", s.Title);
        Assert.Equal(AgentSessionStatus.Completed, s.Status);
        Assert.Equal("C:\\proj\\demo", s.ProjectPath);
        Assert.Equal("demo", s.ProjectName);
    }

    [Fact]
    public void WorkBuddy_无ai标题_回退首条user文本()
    {
        var sessions = ScanWorkBuddy(
            Line(WbMessage("user", "completed", "C:\\proj\\demo", "修复登录bug")),
            Line(WbMessage("assistant", "completed", "C:\\proj\\demo", "好的")));

        Assert.Equal("修复登录bug", Assert.Single(sessions).Title);
    }

    [Fact]
    public void WorkBuddy_尾部assistant未完成_判运行中()
    {
        var sessions = ScanWorkBuddy(
            Line(new JObject { ["type"] = "ai-title", ["aiTitle"] = "任务", ["cwd"] = "C:\\proj\\demo" }),
            Line(WbMessage("assistant", "incomplete", "C:\\proj\\demo", "进行中…")));

        Assert.Equal(AgentSessionStatus.Running, Assert.Single(sessions).Status);
    }

    [Fact]
    public void WorkBuddy_尾部工具调用未收尾_判运行中()
    {
        var sessions = ScanWorkBuddy(
            Line(new JObject { ["type"] = "ai-title", ["aiTitle"] = "任务", ["cwd"] = "C:\\proj\\demo" }),
            Line(WbMessage("assistant", "completed", "C:\\proj\\demo", "先前的收尾")),
            Line(new JObject { ["type"] = "function_call", ["cwd"] = "C:\\proj\\demo" }));

        Assert.Equal(AgentSessionStatus.Running, Assert.Single(sessions).Status);
    }
}