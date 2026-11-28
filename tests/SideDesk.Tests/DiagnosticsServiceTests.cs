using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using SideDesk.Framework;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>诊断包导出（issue #5）：zip 内容完整性 + 失败不留半截产物</summary>
    [Collection("PomodoroServiceSeam")]   // 改写 DiagnosticsService 静态接缝与 RuntimeLog.DirOverride，与同族用例串行防互踩
    public class DiagnosticsServiceTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "sidedesk-diag-" + Guid.NewGuid().ToString("N"));

        public DiagnosticsServiceTests() => Directory.CreateDirectory(_dir);
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        [Fact]
        public void 导出诊断包_含版本环境插件清单与全部日志()
        {
            var logDir = Path.Combine(_dir, "Logs");
            Directory.CreateDirectory(logDir);
            File.WriteAllText(Path.Combine(logDir, "app.log"), "[2026-10-02 10:00:00.000] [INFO] hello" + Environment.NewLine);
            File.WriteAllText(Path.Combine(logDir, "app.old.log"), "old" + Environment.NewLine);

            var originLog = RuntimeLog.DirOverride;
            var originProvider = DiagnosticsService.PluginsJsonProvider;
            var originOut = DiagnosticsService.OutputDirOverride;
            try
            {
                RuntimeLog.DirOverride = logDir;
                DiagnosticsService.PluginsJsonProvider = () => "{\"count\":2,\"plugins\":[]}";
                DiagnosticsService.OutputDirOverride = Path.Combine(_dir, "out");

                var zipPath = DiagnosticsService.CreateBundle();

                Assert.True(File.Exists(zipPath));
                Assert.EndsWith(".zip", zipPath);
                using var zip = ZipFile.OpenRead(zipPath);
                var names = zip.Entries.Select(en => en.FullName).ToList();
                Assert.Contains("version.txt", names);
                Assert.Contains("environment.txt", names);
                Assert.Contains("plugins.json", names);
                Assert.Contains("manifest.txt", names);
                Assert.Contains("logs/app.log", names);
                Assert.Contains("logs/app.old.log", names);   // 滚动产物一并收入

                Assert.False(string.IsNullOrWhiteSpace(ReadEntry(zip, "version.txt")));
                Assert.Contains("app_version=", ReadEntry(zip, "environment.txt"));
                Assert.Contains("\"count\":2", ReadEntry(zip, "plugins.json"));
                Assert.Contains("hello", ReadEntry(zip, "logs/app.log"));
            }
            finally
            {
                RuntimeLog.DirOverride = originLog;
                DiagnosticsService.PluginsJsonProvider = originProvider;
                DiagnosticsService.OutputDirOverride = originOut;
            }
        }

        [Fact]
        public void 日志目录不存在_仍能导出且不含logs条目()
        {
            var originLog = RuntimeLog.DirOverride;
            var originOut = DiagnosticsService.OutputDirOverride;
            try
            {
                RuntimeLog.DirOverride = Path.Combine(_dir, "不存在");   // 从未创建的日志目录
                DiagnosticsService.OutputDirOverride = Path.Combine(_dir, "out2");

                var zipPath = DiagnosticsService.CreateBundle();

                using var zip = ZipFile.OpenRead(zipPath);
                Assert.DoesNotContain(zip.Entries, e => e.FullName.StartsWith("logs/"));
                Assert.Contains(zip.Entries, e => e.FullName == "environment.txt");   // 其余内容照常产出
            }
            finally
            {
                RuntimeLog.DirOverride = originLog;
                DiagnosticsService.OutputDirOverride = originOut;
            }
        }

        [Fact]
        public void 导出失败_不留半截tmp文件()
        {
            var notADir = Path.Combine(_dir, "notadir");
            File.WriteAllText(notADir, "x");   // 拿一个文件当输出目录 → CreateDirectory 必失败

            Assert.ThrowsAny<Exception>(() => DiagnosticsService.CreateBundle(notADir));
            Assert.Empty(Directory.GetFiles(_dir, "*.tmp", SearchOption.AllDirectories));
        }

        private static string ReadEntry(ZipArchive zip, string name)
        {
            var entry = zip.GetEntry(name);
            Assert.NotNull(entry);
            using var reader = new StreamReader(entry!.Open(), Encoding.UTF8);
            return reader.ReadToEnd();
        }
    }
}
