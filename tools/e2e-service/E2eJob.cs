using System.Text.Json.Serialization;

namespace SideDesk.E2eService;

/// <summary>作业状态。串行单车道：Queued → Running → Succeeded/Failed/Canceled。</summary>
public enum E2eJobStatus
{
    Queued,
    Running,
    Succeeded,   // dotnet test 退出码 0 且无失败用例
    Failed,      // 退出码非 0，或解析出失败用例
    Canceled,    // 收到取消请求，进程树被终止
}

/// <summary>失败用例（来自 TRX 的 UnitTestResult outcome="Failed"）。</summary>
public sealed record E2eFailedTest(string Name, string Message);

/// <summary>
/// 一个 E2E 作业（不可变字段 + 受锁保护的运行期状态）。
/// 对外只暴露 <see cref="ToView"/> 的快照，避免 HTTP 序列化与运行期写入竞态。
/// </summary>
public sealed class E2eJob
{
    public string Id { get; }
    public string Suite { get; }
    public string Filter { get; }
    public bool NoBuild { get; }
    public string Configuration { get; }
    /// <summary>是否设 CI=true 驱动被测套件（见 E2eJobRunner.ExecuteAsync 注释）</summary>
    public bool CiMode { get; init; } = true;
    public string JobDir { get; }
    public string CommandLine { get; }
    public DateTimeOffset QueuedUtc { get; } = DateTimeOffset.UtcNow;

    public E2eJobStatus Status { get; private set; } = E2eJobStatus.Queued;
    public DateTimeOffset? StartedUtc { get; private set; }
    public DateTimeOffset? FinishedUtc { get; private set; }
    public int? ExitCode { get; private set; }
    public int Total { get; private set; }
    public int Passed { get; private set; }
    public int Failed { get; private set; }
    public int Skipped { get; private set; }
    public string? TrxPath { get; private set; }
    public string? Error { get; private set; }
    public string StdoutPath => Path.Combine(JobDir, "stdout.log");
    public string StderrPath => Path.Combine(JobDir, "stderr.log");

    // 内部：热取消句柄与失败明细（同一把锁保护）
    internal CancellationTokenSource Cts { get; } = new();
    private readonly List<E2eFailedTest> _failedTests = new();

    /// <summary>终态信号：<see cref="Finish"/> 置位，<c>POST /run</c> 据此等待（免轮询）。</summary>
    internal TaskCompletionSource Completion { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public E2eJob(string id, string suite, string filter, bool noBuild, string configuration, string jobDir, string commandLine)
    {
        Id = id; Suite = suite; Filter = filter; NoBuild = noBuild;
        Configuration = configuration; JobDir = jobDir; CommandLine = commandLine;
        Directory.CreateDirectory(jobDir);
    }

    internal List<E2eFailedTest> FailedTestsSnapshot()
    {
        lock (_failedTests) return new List<E2eFailedTest>(_failedTests);
    }

    internal void AddFailedTests(IEnumerable<E2eFailedTest> tests)
    {
        lock (_failedTests) _failedTests.AddRange(tests);
    }

    /// <summary>进入 Running（记录起点）。</summary>
    internal void MarkRunning()
    {
        StartedUtc = DateTimeOffset.UtcNow;
        Status = E2eJobStatus.Running;
    }

    /// <summary>终结作业：写末态、耗时、退出码。</summary>
    internal void Finish(E2eJobStatus status, int? exitCode, E2eCounters counters, string? trxPath, string? error)
    {
        Status = status;
        ExitCode = exitCode;
        Total = counters.Total; Passed = counters.Passed; Failed = counters.Failed; Skipped = counters.Skipped;
        TrxPath = trxPath;
        Error = error;
        FinishedUtc = DateTimeOffset.UtcNow;
        Completion.TrySetResult();
    }

    public E2eJobView ToView() => new(
        Id, Suite, Filter, NoBuild, Configuration, JobDir, CommandLine,
        Status.ToString().ToLowerInvariant(),
        QueuedUtc, StartedUtc, FinishedUtc,
        StartedUtc is { } s && FinishedUtc is { } f ? (long)(f - s).TotalMilliseconds : null,
        ExitCode, Total, Passed, Failed, Skipped,
        FailedTestsSnapshot(), TrxPath, StdoutPath, StderrPath, Error);
}

/// <summary>作业的只读快照（HTTP 响应体）。</summary>
public sealed record E2eJobView(
    string Id, string Suite, string Filter, bool NoBuild, string Configuration, string JobDir, string CommandLine,
    string Status, DateTimeOffset QueuedUtc, DateTimeOffset? StartedUtc, DateTimeOffset? FinishedUtc,
    long? DurationMs, int? ExitCode, int Total, int Passed, int Failed, int Skipped,
    IReadOnlyList<E2eFailedTest> FailedTests, string? TrxPath, string StdoutPath, string StderrPath, string? Error);

/// <summary>vstest 汇总计数。</summary>
public readonly record struct E2eCounters(int Total, int Passed, int Failed, int Skipped)
{
    public static readonly E2eCounters Empty = new(0, 0, 0, 0);
}
