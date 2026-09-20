using System;
using System.IO;

namespace SideDesk.TestKit
{
    /// <summary>
    /// 临时测试环境：一次性目录 + 自动清理，供单测/集成测试共享。
    /// 用法：using var env = TempEnv.Create();  env.Path 下操作文件。
    /// </summary>
    public sealed class TempEnv : IDisposable
    {
        public string RootPath { get; }
        private bool _disposed;

        private TempEnv(string path) => RootPath = path;

        public static TempEnv Create()
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sidedesk-testkit", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return new TempEnv(path);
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
            try { Directory.Delete(RootPath, true); } catch { /* 清理失败不阻塞 */ }
        }
    }
}
