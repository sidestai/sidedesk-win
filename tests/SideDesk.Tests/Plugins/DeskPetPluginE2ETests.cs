using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SideDesk.Models;
using SideDesk.Services.Plugins;
using Xunit;

namespace SideDesk.Tests.Plugins;

/// <summary>
/// 桌宠插件的**宿主侧端到端**（issue #188 / html-plugin-spec）：宿主认包 → aiInfo 拿到模型身份
/// → 皮肤表按 providerId 出形象 → 页面真按这套皮肤渲染。
///
/// <para>皮肤解析是 ECMAScript（assets/skins.js），C# 侧没有第二份实现也**不该有**（两份实现必漂移）。
/// 所以这里用本机 node 真执行插件自带的脚本文件——测的是包里那份代码，不是抄一份过来的副本。</para>
///
/// <para>三类断言分工：① 宿主加载与包契约（C#）；② 皮肤表行为（node 真执行）；
/// ③ "aiInfo 的结果就是换装的输入"这条链路（C# 出 providerId → 同一份脚本出皮肤）。</para>
/// </summary>
public class DeskPetPluginE2ETests
{
    // 测试宿主没有 App.OnStartup 的装配：本组用例直接加载真实插件包，需先登记组合根（ADR-0025）
    static DeskPetPluginE2ETests() => SideDesk.Composition.AppContainer.Register(() => new PluginLoaderService());

    private const string PluginId = "desk-pet";

    private static string PluginDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "plugins", "DeskPet");
            if (File.Exists(Path.Combine(candidate, "plugin.json"))) return candidate;
        }
        throw new InvalidOperationException("未找到 plugins/DeskPet（从测试目录向上 8 层内）");
    }

    // ---------- 宿主加载与包契约 ----------

    [Fact]
    public void 宿主加载_包通过校验并注册为HTML插件()
    {
        var loaded = SideDesk.Composition.AppContainer.Resolve<PluginLoaderService>().LoadDevPlugin(PluginDirectory());
        try
        {
            Assert.NotNull(loaded);
            Assert.Equal(PluginId, loaded!.Config.Id);
            Assert.Equal("html", loaded.Config.Mode, ignoreCase: true);
            Assert.IsType<HtmlPluginAdapter>(loaded.Instance);
            // 桌宠要陪聊也要读当前模型身份，缺 ai 权限两者皆废
            Assert.True(HtmlPluginAiBridge.HasPermission(loaded.Config));
        }
        finally
        {
            SideDesk.Composition.AppContainer.Resolve<PluginLoaderService>().UnloadPlugin(PluginId);
        }
    }

    [Fact]
    public void 图标不用emoji_红线10()
    {
        var dir = PluginDirectory();
        var raw = JObject.Parse(File.ReadAllText(Path.Combine(dir, "plugin.json")));
        var icon = raw.Value<string?>("icon");
        Assert.False(string.IsNullOrWhiteSpace(icon), "桌宠必须声明图标（缺省图标会让插件列表出现空位）");
        Assert.True(File.Exists(Path.Combine(dir, icon!.Replace('/', Path.DirectorySeparatorChar))),
            $"icon=\"{icon}\" 指向的文件不存在；红线 #10 禁止 emoji 作图标，必须是包内 SVG/图片文件");
        // emoji 检测：图标字段里出现非 ASCII 的可视字符即为 emoji 徽标（本仓库红线）
        foreach (var ch in icon)
            Assert.True(ch < 128, $"icon 含非 ASCII 字符 '{ch}'——emoji 作图标已被红线 #10 禁止");
    }

    [Fact]
    public void 页面引用_皮肤脚本与模型身份_都走宿主桥()
    {
        var dir = PluginDirectory();
        var module = File.ReadAllText(Path.Combine(dir, "module.html"));
        var pet = File.ReadAllText(Path.Combine(dir, "assets", "pet.js"));

        // 换装的输入来自宿主 aiInfo（模型身份），不是插件自己猜；脚本必须被页面真正引用
        Assert.Contains("assets/skins.js", module, StringComparison.Ordinal);
        Assert.Contains("assets/pet.js", module, StringComparison.Ordinal);
        Assert.Contains("DeskPetSkins.resolve", pet, StringComparison.Ordinal);
        // 桌宠走宿主桥的便捷方法（aiInfo / aiChat），不是 sideDesk.call 的通用形式——
        // 两种形态宿主都要支持，这里钉的是"陪聊与换装都经桥，插件自己不碰网络"
        Assert.Contains("aiInfo(", pet, StringComparison.Ordinal);           // 轮询宿主模型身份（经桥的局部变量调用）
        Assert.Contains("sideDesk.aiChat(", pet, StringComparison.Ordinal);  // 陪聊同样只走桥
        Assert.DoesNotContain("api.deepseek.com", module, StringComparison.Ordinal);
        Assert.DoesNotContain("api.deepseek.com", pet, StringComparison.Ordinal);
        Assert.DoesNotContain("fetch(", pet, StringComparison.Ordinal);
    }

    // ---------- 皮肤表（node 真执行包内脚本） ----------

    [Fact]
    public async Task 已知provider_命中预设皮肤与耳形()
    {
        var skin = await ResolveSkinAsync("deepseek");
        Assert.Equal("#7d9bff", skin.Value<string>("body"));
        Assert.Equal("cat", skin.Value<string>("ear"));
        Assert.False(string.IsNullOrWhiteSpace(skin.Value<string>("ears")), "耳形必须产出 SVG 标记");
        Assert.Contains("<", skin.Value<string>("ears")!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("qwen")]
    [InlineData("glm")]
    [InlineData("kimi")]
    [InlineData("openai")]
    [InlineData("anthropic")]
    public async Task 各provider皮肤齐全_耳形非空(string providerId)
    {
        var skin = await ResolveSkinAsync(providerId);
        foreach (var key in new[] { "body", "body2", "belly", "accent", "ink" })
            Assert.False(string.IsNullOrWhiteSpace(skin.Value<string>(key)), $"{providerId} 缺 {key}");
        Assert.False(string.IsNullOrWhiteSpace(skin.Value<string>("ears")));
    }

    [Fact]
    public async Task 未知provider_走哈希兜底且稳定()
    {
        var a = await ResolveSkinAsync("some-unknown-relay");
        var b = await ResolveSkinAsync("some-unknown-relay");

        // 稳定性是硬要求：同一个未知 provider 每次启动都得是同一张脸，否则桌宠每次变色
        Assert.Equal(a.ToString(Newtonsoft.Json.Formatting.None), b.ToString(Newtonsoft.Json.Formatting.None));

        var known = await ResolveSkinAsync("deepseek");
        Assert.NotEqual(known.Value<string>("body"), a.Value<string>("body"));
        Assert.Contains("hsl(", a.Value<string>("body")!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 四种耳形都能产出标记()
    {
        foreach (var ear in new[] { "cat", "round", "antenna", "tuft" })
        {
            var ears = await BuildEarsAsync(ear);
            Assert.Contains(ear == "round" ? "<circle" : "<path", ears, StringComparison.Ordinal);
        }
    }

    // ---------- aiInfo → 换装链路 ----------

    [Fact]
    public async Task 宿主aiInfo的providerId_就是换装输入()
    {
        // 宿主侧：只下发模型身份（providerId），密钥与 base 地址一律不下发
        var info = HtmlPluginAiBridge.BuildInfo(new AIModelInfo
        {
            Id = "deepseek",
            Name = "深度求索 (DeepSeek)",
            ApiBaseUrl = "https://example.internal/v1",
            DefaultModelId = "deepseek-flash",
            Region = "cn",
        }, hasKey: true, customModelId: "");

        var providerId = info.Value<string>("providerId");
        Assert.Equal("deepseek", providerId);
        Assert.DoesNotContain("example.internal", info.ToString(Newtonsoft.Json.Formatting.None), StringComparison.Ordinal);

        // 插件侧：拿同一个 providerId 去查皮肤表——两端必须落在同一套配色上
        var skin = await ResolveSkinAsync(providerId!);
        Assert.Equal("#7d9bff", skin.Value<string>("body"));
        Assert.Equal("cat", skin.Value<string>("ear"));
    }

    // ---------- 夹具：node 执行包内 skins.js ----------

    private static string NodeExe()
    {
        // 主动探测而非"跑不通就算了"：CI（setup-node）与本机都有 node，
        // 找不到就红着提示，比静默跳过把脚本漂移放过去好
        var candidates = new[]
        {
            "node",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "nodejs", "node.exe"),
        };
        foreach (var c in candidates)
        {
            if (Path.IsPathRooted(c)) { if (File.Exists(c)) return c; continue; }
            var probe = new ProcessStartInfo("node", "--version")
            { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
            try
            {
                using var p = Process.Start(probe);
                if (p != null && p.WaitForExit(3000) && p.ExitCode == 0) return "node";
            }
            catch { /* 继续下一个候选 */ }
        }
        Assert.Fail("未找到 node：桌宠皮肤表的契约用例需要 node 真执行包内脚本（CI 已 setup-node）");
        throw new InvalidOperationException("unreachable");
    }

    /// <summary>在 node 里加载包内 skins.js，返回 resolve(providerId) 的结果（含 buildEars 产出）。</summary>
    private static async Task<JObject> ResolveSkinAsync(string providerId)
    {
        var dir = PluginDirectory();
        var script = Path.Combine(dir, "assets", "skins.js").Replace('\\', '/');
        var runner = "globalThis.window=globalThis;"
                     + $"require({JsString(script)});"
                     + "const id=process.argv[1];"
                     + "const s=window.DeskPetSkins.resolve(id);"
                     + "console.log(JSON.stringify({body:s.body,body2:s.body2,belly:s.belly,accent:s.accent,ink:s.ink,ear:s.ear,ears:window.DeskPetSkins.buildEars(id,s)}));";
        var json = await RunNodeAsync(runner, providerId);
        return JObject.Parse(json);
    }

    /// <summary>指定耳形的构建器产出（借 fallback 的哈希分派验证四种耳形都真的能画）。</summary>
    private static async Task<string> BuildEarsAsync(string ear)
    {
        var dir = PluginDirectory();
        var script = Path.Combine(dir, "assets", "skins.js").Replace('\\', '/');
        // 直接取内部构建器：耳形表是私有的，但 buildEars 会按 skin.ear 分派——构造一个只指定耳形的皮肤
        var runner = "globalThis.window=globalThis;"
                     + $"require({JsString(script)});"
                     + "const ear=process.argv[1];"
                     + "console.log(window.DeskPetSkins.buildEars('probe',{body:'#000',body2:'#111',belly:'#eee',accent:'#f00',ink:'#222',ear:ear}));";
        return await RunNodeAsync(runner, ear);
    }

    private static async Task<string> RunNodeAsync(string runner, string arg)
    {
        var psi = new ProcessStartInfo
        {
            FileName = NodeExe(),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-e");
        psi.ArgumentList.Add(runner);
        psi.ArgumentList.Add(arg);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("node 启动失败");
        var stdout = await p.StandardOutput.ReadToEndAsync();
        var stderr = await p.StandardError.ReadToEndAsync();
        p.WaitForExit(20000);
        Assert.True(p.ExitCode == 0 && !string.IsNullOrWhiteSpace(stdout),
            $"node 执行失败（exit {p.ExitCode}）：{stderr}");
        return stdout.Trim();
    }

    private static string JsString(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
