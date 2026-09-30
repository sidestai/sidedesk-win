using System;
using System.IO;

namespace SideDesk.TestKit
{
    /// <summary>
    /// 临时测试环境：一次性目录 + 自动清理，供单测/集成测试共享。
    /// 用法：using var env = TempEnv.Create();  env.RootPath 下操作文件。
    ///
    /// 生命周期（两层回收，修机制非补症状）：
    /// 1. Dispose：先 SqliteConnection.ClearAllPools()（WAL + Shared 缓存的连接池持有文件锁，
    ///    不清池删除必失败——曾因此静默残留 42 个目录），删除失败重试一次后放弃；
    /// 2. 模块初始化器：程序集加载时回收 sidedesk-testkit 下超过 24h 的陈旧残留
    ///    （进程被强杀/删失败穿越重试的最后兜底；活跃并行测试目录时间是新的，不会误删）。
    /// </summary>
    public sealed class TempEnv : IDisposable
    {
        public string RootPath { get; }
        private bool _disposed;

        private TempEnv(string path) => RootPath = path;

        /// <summary>临时环境根目录（%TEMP%\sidedesk-testkit）</summary>
        public static string RootDir => System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sidedesk-testkit");

        public static TempEnv Create()
        {
            var path = System.IO.Path.Combine(RootDir, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return new TempEnv(path);
        }

        /// <summary>回收陈旧残留：删除最后写入超过 24 小时的目录（模块加载时执行一次；静默容错）</summary>
        [System.Runtime.CompilerServices.ModuleInitializer]
        internal static void PurgeStaleRoots()
        {
            try
            {
                if (!Directory.Exists(RootDir)) return;
                var cutoff = DateTime.UtcNow.AddHours(-24);
                foreach (var dir in Directory.GetDirectories(RootDir))
                {
                    try { if (Directory.GetLastWriteTimeUtc(dir) < cutoff) Directory.Delete(dir, true); }
                    catch { /* 单个失败不影响其余 */ }
                }
            }
            catch { /* 回收兜底失败不阻塞测试加载 */ }
        }

        /// <summary>在临时目录下创建文件并返回完整路径</summary>
        public string WriteFile(string name, string content)
        {
            var p = PathCombine(name);
            File.WriteAllText(p, content);
            return p;
        }

        /// <summary>读取临时目录下的文件</summary>
        public string ReadFile(string name) => File.ReadAllText(PathCombine(name));

        public bool FileExists(string name) => File.Exists(PathCombine(name));

        public string PathCombine(string name) => System.IO.Path.Combine(RootPath, name);

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            // WAL + Shared 缓存模式下连接池持有 db 文件锁，不清池删除必失败
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try { Directory.Delete(RootPath, true); return; }
                catch (IOException) when (attempt == 0) { System.Threading.Thread.Sleep(200); } // WAL 收尾窗口
                catch { return; /* 静默放弃，由 PurgeStaleRoots 24h 后兜底回收 */ }
            }
        }
    }
}
