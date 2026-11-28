using System;
using System.IO;
using SideDesk.Models;
using SideDesk.Services.Modules;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 端到端复现 #732：真实写出 module.json 到临时模块目录，再让 ModuleCatalog 扫它。
/// 前面 ModuleCardMountTests 只测了「字符串 → ModuleManifest → HasMount」，
/// 这里补上「文件系统 → Scan → BuildPicker 的过滤条件」这一段。
/// </summary>
public class ModuleCatalogScanTests : IDisposable
{
    private readonly string _root;

    public ModuleCatalogScanTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "sidedesk-732-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        ModuleCatalog.DirOverride = _root;
    }

    public void Dispose()
    {
        ModuleCatalog.DirOverride = null;
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private void WriteModule(string dirName, string json)
    {
        var d = Path.Combine(_root, dirName);
        Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, "module.json"), json);
    }

    private const string VcodeManifest = """
    {
      "id": "vcode",
      "name": "Vcode",
      "version": "0.2.1-alpha.3",
      "entry": "vcode.exe",
      "mounts": ["card"],
      "capabilities": [],
      "provides": [],
      "supersedes": [],
      "apiVersion": 1
    }
    """;

    [Fact]
    public void 真实目录扫描_声明card的模块应出现在卡片形态列表()
    {
        WriteModule("vcode", VcodeManifest);

        var all = new ModuleCatalog().Scan();

        Assert.Single(all);
        Assert.Equal("vcode", all[0].Id);
        // BuildPicker 的过滤条件就是这一句（ModuleUiCardBuilder.cs:54）
        Assert.True(all[0].HasMount(ModuleMountKind.Card), "vcode 应被判定为卡片形态");
    }

    [Fact]
    public void 真实目录扫描_多个模块只挑出card形态()
    {
        WriteModule("vcode", VcodeManifest);
        WriteModule("bg", """{"id":"bg","name":"BG","entry":"bg.exe","mounts":["background"]}""");
        WriteModule("none", """{"id":"none","name":"None","entry":"n.exe"}""");

        var all = new ModuleCatalog().Scan();
        Assert.Equal(3, all.Count);

        var cardModules = System.Linq.Enumerable.ToList(
            System.Linq.Enumerable.Where(all, m => m.HasMount(ModuleMountKind.Card)));
        Assert.Single(cardModules);
        Assert.Equal("vcode", cardModules[0].Id);
    }

    [Fact]
    public void 真实目录扫描_坏清单被跳过但不影响其它()
    {
        WriteModule("vcode", VcodeManifest);
        WriteModule("broken", "{ not json ");

        var all = new ModuleCatalog().Scan();

        Assert.Single(all);
        Assert.Equal("vcode", all[0].Id);
    }
}
