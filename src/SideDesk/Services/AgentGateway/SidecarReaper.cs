using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SideDesk.Services.AgentGateway;

/// <summary>
/// 边车进程回收器（ADR-0013，批 2）：把 node 边车挂进 kill-on-close 的 Win32 Job Object——
/// 宿主无论正常退出、崩溃还是被强杀，内核关闭作业句柄的瞬间即连带回收边车及其子进程
/// （agent 任务拉起的 claude CLI 等）。机制与 tests/SideDesk.TestKit 的 ProcessReaper 同源
/// （#54 的教训），此处为产品侧的精简版：只保留创建与挂载，不做查询。
/// 此前产品侧完全没有回收：宿主退出后 node 边车继续存活（Windows 子进程不随父进程退出）。
/// </summary>
internal static class SidecarReaper
{
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr hJob, int jobObjectInfoClass,
        ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInfo, int cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    private static readonly Lazy<IntPtr> _job = new(CreateKillOnCloseJob);

    private static IntPtr CreateKillOnCloseJob()
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero)
            throw new InvalidOperationException($"CreateJobObject 失败，Win32Error={Marshal.GetLastWin32Error()}");
        var info = default(JOBOBJECT_EXTENDED_LIMIT_INFORMATION);
        info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref info,
                Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
            throw new InvalidOperationException(
                $"SetInformationJobObject(KILL_ON_JOB_CLOSE) 失败，Win32Error={Marshal.GetLastWin32Error()}");
        return job;
    }

    /// <summary>
    /// 把边车进程挂进回收作业（之后它拉起的子进程自动继承）。
    /// 挂载失败不阻断启动：Job Object 是崩溃路径的兜底，正常退出路径还有显式 Shutdown——
    /// 双保险断一路不至于废掉整条链路（与测试侧"失败即抛"的取向不同，产品侧可用性优先）。
    /// </summary>
    internal static void Attach(Process process)
    {
        try
        {
            if (!AssignProcessToJobObject(_job.Value, process.Handle))
                Framework.RuntimeLog.Warn("AgentGateway",
                    $"边车挂载回收作业失败（不影响本次任务，仅失去崩溃兜底），Win32Error={Marshal.GetLastWin32Error()}");
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("AgentGateway", "边车挂载回收作业异常: " + ex.Message);
        }
    }
}
