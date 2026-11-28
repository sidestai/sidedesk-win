using System.IO;
using SideDesk.Framework;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>RuntimeLog 纯逻辑：级别解析 / 日志文件大小滚动（临时目录隔离）</summary>
    public class RuntimeLogTests
    {
        // ---------- ParseLevel ----------

        [Theory]
        [InlineData("debug", RuntimeLog.Level.Debug)]
        [InlineData("DEBUG", RuntimeLog.Level.Debug)]
        [InlineData(" info ", RuntimeLog.Level.Info)]
        [InlineData("Info", RuntimeLog.Level.Info)]
        [InlineData("warn", RuntimeLog.Level.Warn)]
        [InlineData("Warning", RuntimeLog.Level.Warn)]
        [InlineData("error", RuntimeLog.Level.Error)]
        [InlineData("", RuntimeLog.Level.Info)]
        [InlineData(null, RuntimeLog.Level.Info)]
        [InlineData("verbose", RuntimeLog.Level.Info)]
        [InlineData("警告", RuntimeLog.Level.Info)]
        public void ParseLevel_MapsAndFallsBack(string? input, RuntimeLog.Level expected)
            => Assert.Equal(expected, RuntimeLog.ParseLevel(input));

        // ---------- RollIfNeeded ----------

        private static string TempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "sidedesk-tests", System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        [Fact]
        public void RollIfNeeded_UnderLimit_NothingHappens()
        {
            string dir = TempDir();
            try
            {
                string p = Path.Combine(dir, "app.log");
                File.WriteAllText(p, "small");
                RuntimeLog.RollIfNeeded(p, ".log", 1, 100);
                Assert.True(File.Exists(p));
                Assert.Equal("small", File.ReadAllText(p));
                Assert.False(File.Exists(Path.Combine(dir, "app.1.log")));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void RollIfNeeded_Keep1_OverLimit_RollsOne()
        {
            string dir = TempDir();
            try
            {
                string p = Path.Combine(dir, "app.log");
                File.WriteAllText(p, new string('a', 200));
                RuntimeLog.RollIfNeeded(p, ".log", 1, 100);
                Assert.False(File.Exists(p), "原文件应已滚走");
                string rolled = Path.Combine(dir, "app.1.log");
                Assert.True(File.Exists(rolled));
                Assert.Equal(200, File.ReadAllText(rolled).Length);
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void RollIfNeeded_Keep1_ReplacesExistingBackupOnRepeatedRollover()
        {
            string dir = TempDir();
            try
            {
                string p = Path.Combine(dir, "app.log");
                string rolled = Path.Combine(dir, "app.1.log");
                File.WriteAllText(p, new string('a', 200));
                RuntimeLog.RollIfNeeded(p, ".log", 1, 100);

                File.WriteAllText(p, new string('b', 300));
                RuntimeLog.RollIfNeeded(p, ".log", 1, 100);

                Assert.False(File.Exists(p));
                Assert.Equal(300, File.ReadAllText(rolled).Length);
                Assert.Equal('b', File.ReadAllText(rolled)[0]);
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void RollIfNeeded_Keep5_ShiftsAndDeletesOldest()
        {
            string dir = TempDir();
            try
            {
                string p = Path.Combine(dir, "crash.log");
                File.WriteAllText(p, "current");
                File.WriteAllText(Path.Combine(dir, "crash.1.log"), "v1");
                File.WriteAllText(Path.Combine(dir, "crash.2.log"), "v2");
                File.WriteAllText(Path.Combine(dir, "crash.3.log"), "v3");
                File.WriteAllText(Path.Combine(dir, "crash.4.log"), "v4-oldest");

                RuntimeLog.RollIfNeeded(p, ".log", 5, 3);

                Assert.False(File.Exists(p));
                Assert.Equal("current", File.ReadAllText(Path.Combine(dir, "crash.1.log")));
                Assert.Equal("v1", File.ReadAllText(Path.Combine(dir, "crash.2.log")));
                Assert.Equal("v2", File.ReadAllText(Path.Combine(dir, "crash.3.log")));
                Assert.Equal("v3", File.ReadAllText(Path.Combine(dir, "crash.4.log")));
                Assert.False(File.Exists(Path.Combine(dir, "crash.5.log")), "keep=5 只保留 1~4 号滚动份");
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void RollIfNeeded_MissingFile_NoThrow()
        {
            string dir = TempDir();
            try
            {
                RuntimeLog.RollIfNeeded(Path.Combine(dir, "none.log"), ".log", 5, 1);
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
