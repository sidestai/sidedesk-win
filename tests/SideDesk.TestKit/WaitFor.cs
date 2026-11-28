using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace SideDesk.TestKit
{
    /// <summary>
    /// 异步等待工具：轮询直到条件满足或超时——集成测试等文件出现/日志写入/端口可达。
    /// </summary>
    public static class WaitFor
    {
        /// <summary>轮询直到 condition 返回 true，超时抛 TimeoutException</summary>
        public static async Task Until(Func<bool> condition, int timeoutMs = 10000, int intervalMs = 200, string? what = null)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (condition()) return;
                await Task.Delay(intervalMs);
            }
            throw new TimeoutException($"Timeout waiting for {what ?? "condition"} after {timeoutMs}ms");
        }

        /// <summary>轮询直到 asyncCondition 返回 true</summary>
        public static async Task UntilAsync(Func<Task<bool>> condition, int timeoutMs = 10000, int intervalMs = 200, string? what = null)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (await condition()) return;
                await Task.Delay(intervalMs);
            }
            throw new TimeoutException($"Timeout waiting for {what ?? "condition"} after {timeoutMs}ms");
        }
    }
}
