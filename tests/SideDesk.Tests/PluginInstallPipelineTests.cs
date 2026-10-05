using System.IO;
using System.IO.Compression;
using SideDesk.Services.Plugins;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// PluginInstallPipeline 安全校验测试：sha256 完整性、兼容性门禁、zip-slip/zip-bomb 防护。
/// </summary>
public class PluginInstallPipelineTests
{
    // ── VerifySha256 ──────────────────────────────────────────────────

    [Fact]
    public void VerifySha256_匹配_返回True()
    {
        var path = CreateTempFile("hello");
        try
        {
            var expected = PluginInstallPipeline.ComputeSha256(path);
            Assert.True(PluginInstallPipeline.VerifySha256(path, expected));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void VerifySha256_不匹配_返回False()
    {
        var path = CreateTempFile("hello");
        try
        {
            Assert.False(PluginInstallPipeline.VerifySha256(path, new string('a', 64)));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void VerifySha256_期望为空_跳过校验(string? expected)
    {
        var path = CreateTempFile("x");
        try
        {
            Assert.True(PluginInstallPipeline.VerifySha256(path, expected));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ComputeSha256_大小写不敏感比较()
    {
        var path = CreateTempFile("abc");
        try
        {
            var hex = PluginInstallPipeline.ComputeSha256(path);
            Assert.True(PluginInstallPipeline.VerifySha256(path, hex.ToUpperInvariant()));
        }
        finally { File.Delete(path); }
    }

    // ── CheckCompatibility ────────────────────────────────────────────

    [Fact]
    public void CheckCompatibility_无minHostVersion_通过()
    {
        var cfg = new PluginConfig { Id = "x", ApiVersion = 1 };
        Assert.Null(PluginInstallPipeline.CheckCompatibility(cfg, "1.0.0"));
    }

    [Fact]
    public void CheckCompatibility_宿主足够_通过()
    {
        var cfg = new PluginConfig { Id = "x", MinHostVersion = "1.0.0", ApiVersion = 1 };
        Assert.Null(PluginInstallPipeline.CheckCompatibility(cfg, "1.5.0"));
    }

    [Fact]
    public void CheckCompatibility_宿主不足_返回HostTooLow()
    {
        var cfg = new PluginConfig { Id = "x", MinHostVersion = "2.0.0", ApiVersion = 1 };
        Assert.Equal("market.hostVersionTooLow", PluginInstallPipeline.CheckCompatibility(cfg, "1.5.0"));
    }

    [Fact]
    public void CheckCompatibility_ApiVersion过高_返回Unsupported()
    {
        var cfg = new PluginConfig { Id = "x", ApiVersion = 2 };
        Assert.Equal("market.apiVersionUnsupported", PluginInstallPipeline.CheckCompatibility(cfg, "1.0.0"));
    }

    // ── SanitizeDirName ───────────────────────────────────────────────

    [Theory]
    [InlineData("my-plugin", "my-plugin")]
    [InlineData("my_plugin", "my_plugin")]
    [InlineData("My Plugin!", "MyPlugin")]
    [InlineData("../../etc", "etc")]
    [InlineData("", "plugin")]
    [InlineData("///", "plugin")]
    public void SanitizeDirName_清洗非法字符(string input, string expected)
    {
        Assert.Equal(expected, PluginInstallPipeline.SanitizeDirName(input));
    }

    // ── SafeExtractZip：zip slip 防护 ─────────────────────────────────

    [Fact]
    public void SafeExtractZip_ZipSlip越界路径_抛IOException()
    {
        var zipPath = CreateZipWithEntry("../evil.txt", "bad");
        var dest = CreateTempDir();
        try
        {
            Assert.Throws<IOException>(() => PluginInstallPipeline.SafeExtractZip(zipPath, dest));
        }
        finally { Cleanup(zipPath, dest); }
    }

    [Fact]
    public void SafeExtractZip_绝对路径越界_抛IOException()
    {
        // ZipArchive 对绝对路径会以原样写入 FullName，GetFullPath 后跳出目标目录
        var zipPath = CreateZipWithEntry("C:\\Windows\\evil.txt", "bad");
        var dest = CreateTempDir();
        try
        {
            Assert.Throws<IOException>(() => PluginInstallPipeline.SafeExtractZip(zipPath, dest));
        }
        finally { Cleanup(zipPath, dest); }
    }

    [Fact]
    public void SafeExtractZip_合法相对路径_正常解压()
    {
        var zipPath = CreateZipWithEntry("plugin.json", "{}");
        var dest = CreateTempDir();
        try
        {
            PluginInstallPipeline.SafeExtractZip(zipPath, dest);
            Assert.True(File.Exists(Path.Combine(dest, "plugin.json")));
        }
        finally { Cleanup(zipPath, dest); }
    }

    // ── SafeExtractZip：zip bomb 防护 ─────────────────────────────────

    [Fact]
    public void SafeExtractZip_条目数超限_抛IOException()
    {
        var zipPath = Path.Combine(Path.GetTempPath(), $"sd_test_{Guid.NewGuid():N}.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            for (var i = 0; i < 5001; i++)
            {
                var entry = zip.CreateEntry($"f{i}.txt");
                using var s = entry.Open();
                s.WriteByte(0);
            }
        }
        var dest = CreateTempDir();
        try
        {
            Assert.Throws<IOException>(() => PluginInstallPipeline.SafeExtractZip(zipPath, dest));
        }
        finally { Cleanup(zipPath, dest); }
    }

    // ── FindPluginRoot ────────────────────────────────────────────────

    [Fact]
    public void FindPluginRoot_根目录有manifest_返回根()
    {
        var dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "plugin.json"), "{}");
            Assert.Equal(dir, PluginInstallPipeline.FindPluginRoot(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void FindPluginRoot_子目录有manifest_返回子目录()
    {
        var dir = CreateTempDir();
        try
        {
            var sub = Path.Combine(dir, "myplugin");
            Directory.CreateDirectory(sub);
            File.WriteAllText(Path.Combine(sub, "plugin.json"), "{}");
            Assert.Equal(sub, PluginInstallPipeline.FindPluginRoot(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void FindPluginRoot_无manifest_返回Null()
    {
        var dir = CreateTempDir();
        try
        {
            Assert.Null(PluginInstallPipeline.FindPluginRoot(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    // ── 辅助方法 ──────────────────────────────────────────────────────

    private static string CreateTempFile(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"sd_test_{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, content);
        return path;
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"sd_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string CreateZipWithEntry(string entryName, string content)
    {
        var zipPath = Path.Combine(Path.GetTempPath(), $"sd_test_{Guid.NewGuid():N}.zip");
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        var entry = zip.CreateEntry(entryName);
        using var s = entry.Open();
        using var w = new StreamWriter(s);
        w.Write(content);
        return zipPath;
    }

    private static void Cleanup(string zipPath, string dest)
    {
        try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
        try { if (Directory.Exists(dest)) Directory.Delete(dest, true); } catch { }
    }
}
