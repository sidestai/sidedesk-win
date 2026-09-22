using System;
using System.IO;
using SideDesk.Framework;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>运行时配置层（issue #39）：环境变量 > 文件 > 代码默认 三层优先级与模板行为</summary>
    public class RuntimeConfigTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "sidedesk-rc-test-" + Guid.NewGuid().ToString("N"));
        private readonly string? _origEnv;

        public RuntimeConfigTests()
        {
            _origEnv = Environment.GetEnvironmentVariable("SIDESK_TEST_KEY");
            Environment.SetEnvironmentVariable("SIDESK_TEST_KEY", null);
            Environment.SetEnvironmentVariable("SIDESK_WS_PORT", null);
            Directory.CreateDirectory(_dir);
            RuntimeConfig.DirOverride = _dir;
            RuntimeConfig.ResetCacheForTests();
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("SIDESK_TEST_KEY", _origEnv);
            Environment.SetEnvironmentVariable("SIDESK_WS_PORT", null);
            RuntimeConfig.DirOverride = null;
            RuntimeConfig.ResetCacheForTests();
            try { Directory.Delete(_dir, true); } catch { }
        }

        private void WriteConfig(string json)
        {
            File.WriteAllText(Path.Combine(_dir, "runtime-config.json"), json);
            RuntimeConfig.ResetCacheForTests();
        }

        // ---------- 优先级矩阵 ----------

        [Fact]
        public void 无文件无环境变量_用代码默认()
            => Assert.Equal(19191, RuntimeConfig.GetInt("ws.port", RuntimeConfig.WebSocketPortDefault));

        [Theory]
        [InlineData("8080", null, 19191, 8080)]   // 文件 > 默认
        [InlineData("8080", "9090", 19191, 9090)] // 环境 > 文件 > 默认
        [InlineData(null, "9090", 19191, 9090)]   // 环境 > 默认
        public void 整数三层优先级(string? fileVal, string? envVal, int defaultValue, int expected)
        {
            WriteConfig(fileVal != null ? $"{{\"ws.port\": {fileVal}}}" : "{}");
            if (envVal != null) Environment.SetEnvironmentVariable("SIDESK_WS_PORT", envVal);
            Assert.Equal(expected, RuntimeConfig.GetInt("ws.port", defaultValue));
        }

        [Fact]
        public void 文件缺键_回落代码默认()
        {
            WriteConfig("{\"other.key\": 1}");
            Assert.Equal(19191, RuntimeConfig.GetInt("ws.port", RuntimeConfig.WebSocketPortDefault));
        }

        [Fact]
        public void 文件损坏_全量回落不抛()
        {
            WriteConfig("{ not valid json !!!");
            Assert.Equal(19191, RuntimeConfig.GetInt("ws.port", RuntimeConfig.WebSocketPortDefault));
        }

        // ---------- 字符串/布尔 ----------

        [Fact]
        public void 字符串_环境变量优先()
        {
            WriteConfig("{\"api.base\": \"https://file.example.com\"}");
            Assert.Equal("https://file.example.com", RuntimeConfig.GetString("api.base", "default"));
            Environment.SetEnvironmentVariable("SIDESK_TEST_KEY", null);
            Environment.SetEnvironmentVariable("SIDESK_API_BASE", "https://env.example.com");
            Assert.Equal("https://env.example.com", RuntimeConfig.GetString("api.base", "default"));
        }

        [Theory]
        [InlineData("true", true)]
        [InlineData("false", false)]
        [InlineData(null, true)] // 环境变量缺失回落文件/默认
        public void 布尔环境变量解析(string? envVal, bool expected)
        {
            WriteConfig("{\"flag\": true}");
            if (envVal != null) Environment.SetEnvironmentVariable("SIDESK_FLAG", envVal);
            Assert.Equal(expected, RuntimeConfig.GetBool("flag", true));
        }

        // ---------- 模板 ----------

        [Fact]
        public void 模板_无文件时写出含全部默认键()
        {
            Assert.False(File.Exists(Path.Combine(_dir, "runtime-config.json")));
            RuntimeConfig.WriteTemplateIfMissing();
            var path = Path.Combine(_dir, "runtime-config.json");
            Assert.True(File.Exists(path));
            var content = File.ReadAllText(path);
            Assert.Contains("ws.port", content);
            Assert.Contains("mcp.port", content);
        }

        [Fact]
        public void 模板_已存在不覆盖()
        {
            WriteConfig("{\"custom\": 1}");
            RuntimeConfig.WriteTemplateIfMissing();
            Assert.Contains("custom", File.ReadAllText(Path.Combine(_dir, "runtime-config.json")));
        }
    }
}
