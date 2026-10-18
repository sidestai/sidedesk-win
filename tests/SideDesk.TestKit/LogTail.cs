using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace SideDesk.TestKit;

/// <summary>
/// 日志增量读取通道：对正被写入的日志文件做「锚点 + 增量 + 等待」三件事，
/// 进程内（RuntimeLog.DirOverride 场景）与跨进程 E2E（读 SideDesk-test\Logs\app.log）通用。
/// 解决测试侧两个痛点：等日志里程碑不再裸 sleep；断言「某动作之后产生的日志」不再整读全文件。
/// RuntimeLog 用 File.AppendAllText 每次整行落盘（不持句柄），这里以 ReadWrite 共享打开读取。
/// </summary>
public sealed class LogTail
{
    private readonly string _path;

    public LogTail(string path)
    {
        _path = path;
    }

    /// <summary>记录当前文件末尾位置为锚点（文件不存在时为 0）；配合 Since 取「锚点之后」的增量</summary>
    public long Mark() => File.Exists(_path) ? new FileInfo(_path).Length : 0;

    /// <summary>读取全文件的所有完整行（截断中的尾行不算）</summary>
    public string[] Snapshot() => Since(0);

    /// <summary>
    /// 读取从 mark 字节偏移之后新增的完整行。
    /// 文件被清空重来（长度 &lt; mark，例如新一轮 test-mode 启动清目录）时自动回退为从头读。
    /// 未以换行结尾的尾行视为「写入中」而丢弃，下轮再读——避免在半行上误匹配。
    /// </summary>
    public string[] Since(long mark)
    {
        if (!File.Exists(_path)) return Array.Empty<string>();
        var len = new FileInfo(_path).Length;
        if (len < mark) mark = 0;
        if (len == mark) return Array.Empty<string>();

        string text;
        using (var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            fs.Seek(mark, SeekOrigin.Begin);
            using var reader = new StreamReader(fs);
            text = reader.ReadToEnd();
        }

        var lines = text.Split('\n');
        // 最后一段无换行结尾 = 写了一半的行，丢掉等下轮（RuntimeLog 一次写一整行，概率极低但存在）；
        // 以换行结尾时 Split 的尾元素是空串，两种形态都取 lines.Length - 1
        var result = new string[lines.Length - 1];
        for (var i = 0; i < result.Length; i++)
            result[i] = lines[i].TrimEnd('\r');
        return result.Where(l => l.Length > 0).ToArray();
    }

    /// <summary>
    /// 轮询等待一条满足 predicate 的日志行出现（默认只扫 sinceMark 之后的增量），命中即返回该行。
    /// 超时抛 TimeoutException，消息含等待目标描述（what），CI 日志里一眼可见在等什么。
    /// </summary>
    public async Task<string> WaitForLine(Func<string, bool> predicate, int timeoutMs = 10000, long sinceMark = 0, string? what = null)
    {
        string? hit = null;
        await WaitFor.UntilAsync(() =>
        {
            hit = Since(sinceMark).FirstOrDefault(predicate);
            return Task.FromResult(hit != null);
        }, timeoutMs, intervalMs: 200, what ?? "日志行");
        return hit!;
    }

    /// <summary>
    /// 等一条 RuntimeLog 双参形态的行：`[category]` 且消息含 contains。
    /// 例：await tail.WaitForEntry("startup", "boot done", timeoutMs: 30000);
    /// </summary>
    public Task<string> WaitForEntry(string category, string contains, int timeoutMs = 10000, long sinceMark = 0)
    {
        var tag = $"[{category}]";
        return WaitForLine(l => l.Contains(tag) && l.Contains(contains), timeoutMs, sinceMark,
            what: $"日志 [{category}] 含 \"{contains}\"");
    }
}
