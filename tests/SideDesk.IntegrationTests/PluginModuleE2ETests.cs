using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.TestKit;
using Xunit;

namespace SideDesk.IntegrationTests
{
    /// <summary>
    /// 插件与模块的**进程级**端到端（ADR-0004 --test-mode）：真起 SideDesk.exe，不 mock 宿主。
    ///
    /// <para>与契约层的分工：契约层证明"包/协议对不对"，这一层证明"装进真实宿主后到底能不能起来"。
    /// 典型缺口是分发——HTML 插件（酒馆 #187 / 桌宠 #188）至今没有上架路径（issue #196），
    /// 仓库里的包不会自己跑到宿主插件目录，因此这里显式执行一次"安装"再验证宿主确实认了它。</para>
    ///
    /// <para>环境：需要 Debug 构建产物；CI 与本机同。app 在跑会锁 exe —— 构建前先 taskkill。</para>
    /// </summary>
    [Trait("Category", "Integration")]
    public class PluginModuleE2ETests
    {
        private static string ExePath()
        {
            var exe = Path.Combine(ProcessHost.FindRepoRoot(), "src", "SideDesk", "bin", "Debug",
                "net10.0-windows10.0.19041", "SideDesk.exe");
            Assert.True(File.Exists(exe), $"宿主 exe 不存在（先构建解决方案）：{exe}");
            return exe;
        }

        /// <summary>把仓库内插件包复制进宿主插件目录（覆盖式）——等价于一次手工安装。</summary>
        private static void InstallInto(string pluginsDir, string sourceDir)
        {
            Directory.CreateDirectory(pluginsDir);
            foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(sourceDir, file);
                var dst = Path.Combine(pluginsDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(file, dst, overwrite: true);
            }
        }

        [Fact]
        public async Task HTML插件装进宿主插件目录后_被识别并加载()
        {
            var exe = ExePath();
            var pluginsDir = Path.Combine(Path.GetDirectoryName(exe)!, "plugins");
            var root = ProcessHost.FindRepoRoot();
            var installed = new List<string>();

            try
            {
                foreach (var name in new[] { "TavernAI", "DeskPet" })
                {
                    var dst = Path.Combine(pluginsDir, name);
                    InstallInto(dst, Path.Combine(root, "plugins", name));
                    installed.Add(dst);
                }

                using var host = await ProcessHost.StartAsync(exe, testTimeoutSec: 20);

                // 插件加载在启动早期完成，但日志落盘有缓冲 —— poll 等而不是一读定生死
                string[] lines = Array.Empty<string>();
                var deadline = DateTime.UtcNow.AddSeconds(20);
                while (DateTime.UtcNow < deadline)
                {
                    lines = host.ReadAppLog();
                    if (lines.Any(l => l.Contains("plugin loaded: 酒馆 AI 游戏", StringComparison.Ordinal))
                        && lines.Any(l => l.Contains("plugin loaded: 桌宠", StringComparison.Ordinal)))
                        break;
                    await Task.Delay(300);
                }

                Assert.Contains(lines, l => l.Contains("plugin loaded: 酒馆 AI 游戏", StringComparison.Ordinal));
                Assert.Contains(lines, l => l.Contains("plugin loaded: 桌宠", StringComparison.Ordinal));
                Assert.Contains(lines, l => l.Contains("[PluginLoader] loaded", StringComparison.Ordinal));
                // HTML 包不该因为缺 DLL 被当成坏包：失败会走 failed to load plugin 分支
                Assert.DoesNotContain(lines, l => l.Contains("failed to load plugin", StringComparison.Ordinal));
            }
            finally
            {
                // 复制进构建产物的包必须带走：留着会污染后续构建与"真实插件目录"语义
                foreach (var dir in installed)
                {
                    try { Directory.Delete(dir, recursive: true); } catch { /* 清理失败不掩盖断言 */ }
                }
            }
        }

        [Fact]
        public void 模块产物与卡片声明随包_宿主可定位()
        {
            var exe = ExePath();
            var binDir = Path.GetDirectoryName(exe)!;

            // 边车进程：宿主懒激活时按此路径 spawn（DshModuleService / PomodoroModuleService 双路定位之一）
            foreach (var module in new[] { "DshSidecar", "PomodoroSidecar" })
            {
                var moduleExe = Path.Combine(binDir, "modules", module, module + ".exe");
                Assert.True(File.Exists(moduleExe), $"模块产物未随包：{moduleExe}");
            }

            // 声明式卡片：卡片不随包 = UI 里根本没有这张卡，模块再对也用不上
            foreach (var card in new[] { "dsh", "pomodoro" })
            {
                var yaml = Path.Combine(binDir, "resources", "ui", "cards", card + ".yaml");
                Assert.True(File.Exists(yaml), $"卡片声明未随包：{yaml}");
            }
        }
    }
}
