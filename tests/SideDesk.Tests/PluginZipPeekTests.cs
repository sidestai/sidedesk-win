using System;
using System.IO;
using System.IO.Compression;
using SideDesk.Services.Plugins;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 本地 zip 清单窥探（#438 导入前权限确认的数据源）：取 zip 内最浅层 plugin.json 的权限声明，
/// 兼容带/不带根文件夹的包；坏包/无清单返回空集，绝不抛。
/// </summary>
public class PluginZipPeekTests : IDisposable
{
    private readonly string _dir;

    public PluginZipPeekTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "sd-zip-peek-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string BuildZip(string entryPath, string manifestJson)
    {
        var zipPath = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".zip");
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        var entry = zip.CreateEntry(entryPath);
        using var w = new StreamWriter(entry.Open());
        w.Write(manifestJson);
        return zipPath;
    }

    [Fact]
    public void 窥探权限_无根文件夹包()
    {
        var zip = BuildZip("plugin.json", """{"id":"hello","name":"Hello","permissions":["ai","fs.read"]}""");
        Assert.Equal(new[] { "ai", "fs.read" }, PluginInstallPipeline.PeekPermissions(zip));
    }

    [Fact]
    public void 窥探权限_带根文件夹包()
    {
        var zip = BuildZip("hello-world/plugin.json", """{"id":"hello","permissions":["ai"]}""");
        Assert.Equal(new[] { "ai" }, PluginInstallPipeline.PeekPermissions(zip));
    }

    [Fact]
    public void 窥探权限_无权限声明_返回空集()
    {
        var zip = BuildZip("plugin.json", """{"id":"hello"}""");
        Assert.Empty(PluginInstallPipeline.PeekPermissions(zip));
    }

    [Fact]
    public void 窥探权限_坏包_返回空集不抛()
    {
        var bad = Path.Combine(_dir, "not-a-zip.zip");
        File.WriteAllText(bad, "这不是 zip");
        Assert.Empty(PluginInstallPipeline.PeekPermissions(bad));
    }
}
