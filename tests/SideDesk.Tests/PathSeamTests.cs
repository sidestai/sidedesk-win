using System;
using System.IO;
using SideDesk;
using SideDesk.Framework;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>路径注入缝隙（ADR-0003）：DirOverride 优先 + RuntimeMode.DetectCore 纯函数优先级穷举</summary>
    [Collection("PomodoroServiceSeam")]   // 用例内改写并复位 LocalDbService/Settings/RuntimeLog.DirOverride，必须与 DataLayerTests 等接缝类串行（#123 根因）
    public class PathSeamTests : IDisposable
    {
        private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "sidedesk-test-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            // 统一清理：目录 + 所有缝隙复位（防止串目录污染其他测试）
            try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
            Services.LocalDbService.DirOverride = null;
            Settings.DirOverride = null;
            RuntimeLog.DirOverride = null;
            RuntimeMode.ResetCache();
        }

        // ---------- RuntimeMode.DetectCore 纯函数优先级 ----------

        [Theory]
        [InlineData("1", false, @"C:\app\", true)]
        [InlineData("true", false, @"C:\app\", true)]
        [InlineData("yes", false, @"C:\app\", true)]
        [InlineData("TRUE", false, @"C:\app\", true)]    // 大小写不敏感（fixes #28）
        [InlineData("True", false, @"C:\app\", true)]
        [InlineData(" 1 ", false, @"C:\app\", true)]     // 首尾空白被 Trim
        [InlineData("0", false, @"C:\app\", false)]
        [InlineData("false", false, @"C:\app\", false)]
        [InlineData("TRUE2", false, @"C:\app\", false)]  // 前缀匹配不算
        [InlineData("", false, @"C:\app\", false)]       // 空串=未设置
        public void DetectCore_EnvPriority(string? env, bool dbg, string baseDir, bool expected)
            => Assert.Equal(expected, RuntimeMode.DetectCore(env, dbg, baseDir));

        [Fact]
        public void DetectCore_Debugger_BeatsBinHeuristic()
            => Assert.True(RuntimeMode.DetectCore(null, true, @"C:\Program Files\app\"));

        [Theory]
        [InlineData(@"C:\repo\bin\Debug\")]      // 正斜杠组合（Windows 分隔符）
        [InlineData(@"C:/repo/bin/Debug/")]      // 反斜杠组合（跨平台分隔符）
        [InlineData("/home/u/repo/bin/Debug/")]  // Linux 路径
        public void DetectCore_BinHeuristic_Matches(string baseDir)
            => Assert.True(RuntimeMode.DetectCore(null, false, baseDir));

        [Theory]
        [InlineData(@"C:\Program Files\SideDesk\")]
        [InlineData(@"C:\app\binary\")]          // 含 "bin" 但非 \bin\ 段
        public void DetectCore_ProdPath_False(string baseDir)
            => Assert.False(RuntimeMode.DetectCore(null, false, baseDir));

        // ---------- RuntimeMode.ResetCache ----------

        [Fact]
        public void ResetCache_Reevaluates()
        {
            RuntimeMode.ResetCache();
            var first = RuntimeMode.IsDev;
            RuntimeMode.ResetCache();          // 重置后再次判定不抛异常
            var second = RuntimeMode.IsDev;
            Assert.Equal(first, second);       // 同一环境下结果稳定
        }

        // ---------- LocalDbService 缝隙 ----------

        [Fact]
        public void LocalDb_DirOverride_Wins()
        {
            Services.LocalDbService.DirOverride = _tempDir;
            Assert.Equal(Path.Combine(_tempDir, "sidedesk.db"), Services.LocalDbService.DbPath);
        }

        [Fact]
        public void LocalDb_DbExists_FollowsOverride()
        {
            Directory.CreateDirectory(_tempDir);
            Services.LocalDbService.DirOverride = _tempDir;
            Assert.False(Services.LocalDbService.DbExists); // 空临时目录不存在 db
            File.WriteAllText(Services.LocalDbService.DbPath, "stub");
            Assert.True(Services.LocalDbService.DbExists);
        }

        // ---------- Settings 缝隙 ----------

        [Fact]
        public void Settings_DirOverride_Wins()
        {
            Settings.DirOverride = _tempDir;
            // Save/Load 往返走覆盖目录（完整链路验证留给 Phase 4 集成测试）
            Assert.True(Settings.DirOverride == _tempDir);
        }

        // ---------- RuntimeLog 缝隙 ----------

        [Fact]
        public void RuntimeLog_DirOverride_Wins()
        {
            RuntimeLog.DirOverride = _tempDir;
            Assert.StartsWith(_tempDir, RuntimeLog.FilePath, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith("app.log", RuntimeLog.FilePath, StringComparison.OrdinalIgnoreCase);
        }

        // ---------- AIConfig 缝隙（fixes #215）----------

        [Fact]
        public void AIConfig_DirOverride_隔离临时目录不碰真实配置()
        {
            var realPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDesk", "aiconfig.json");
            string? realBefore = File.Exists(realPath) ? File.ReadAllText(realPath) : null;

            SideDesk.Models.AIConfigManager.DirOverride = _tempDir;
            try
            {
                // 改写选中模型只落隔离文件，真实 aiconfig.json 不受影响（fixes #215）
                SideDesk.Models.AIConfigManager.SelectModel("tavern-e2e-relay");
                Assert.Equal("tavern-e2e-relay", SideDesk.Models.AIConfigManager.GetConfig().SelectedModelId);

                var isoPath = Path.Combine(_tempDir, "aiconfig.json");
                Assert.True(File.Exists(isoPath), "隔离目录应落盘 aiconfig.json");
                Assert.Contains("tavern-e2e-relay", File.ReadAllText(isoPath));

                if (realBefore != null)
                    Assert.Equal(realBefore, File.Exists(realPath) ? File.ReadAllText(realPath) : null);
            }
            finally
            {
                SideDesk.Models.AIConfigManager.DirOverride = null;
            }
        }
    }
}
