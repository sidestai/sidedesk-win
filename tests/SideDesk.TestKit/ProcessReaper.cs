using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SideDesk.TestKit;

/// <summary>
/// 测试进程回收器：把 TestKit 拉起的全部进程挂进一个 kill-on-close 的 Win32 Job Object。
/// 作业句柄有意不关闭——测试宿主无论正常结束、崩溃还是被强杀（调试器停止/超时/kill），
/// 内核关闭句柄的瞬间即整体回收挂载进程及其子进程（如 SideDesk 拉起的隐藏浏览器），
/// 从机制上杜绝孤儿 GUI 进程残留桌面（#54）。
/// </summary>
public static class ProcessReaper
{
    // 进程内单作业：所有 TestKit 拉起的进程共用；Lazy 保证多测试并行下只创建一次
    private static readonly Lazy<IntPtr> _job = new(CreateKillOnCloseJob);

    private const int JobObjectExtendedLimitInformation = 9;
    private const int JobObjectBasicProcessIdList = 3;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

    #region Win32

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr hJob, int jobObjectInfoClass,
        ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInfo, int cbJobObjectInfoLength);

    // 注意：真实签名有第 5 个出参 lpReturnLength——声明缺参会残留寄存器垃圾值，内核写回时得 998
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(IntPtr hJob, int jobObjectInfoClass,
        ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInfo, int cbJobObjectInfoLength,
        IntPtr lpReturnLength);

    // PID 列表查询走非托管缓冲（变长数组无法用固定结构体表达），与上面的强类型重载同一入口
    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "QueryInformationJobObject")]
    private static extern bool QueryInformationJobObjectRaw(IntPtr hJob, int jobObjectInfoClass,
        IntPtr lpJobObjectInfo, int cbJobObjectInfoLength, IntPtr lpReturnLength);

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

    #endregion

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
    /// 把进程挂进回收作业——之后它启动的子进程自动继承作业。
    /// 失败即抛异常：回收是安全机制，不允许静默降级（Win8+ 支持嵌套作业，失败属异常情况）。
    /// </summary>
    public static void Attach(Process process)
    {
        if (!AssignProcessToJobObject(_job.Value, process.Handle))
            throw new InvalidOperationException(
                $"AssignProcessToJobObject(PID {process.Id}) 失败，Win32Error={Marshal.GetLastWin32Error()}");
    }

    /// <summary>作业是否已设置 kill-on-close 标志（单测用：验证兜底机制确实装配到位）。</summary>
    public static bool IsKillOnCloseEnabled
    {
        get
        {
            var info = default(JOBOBJECT_EXTENDED_LIMIT_INFORMATION);
            if (!QueryInformationJobObject(_job.Value, JobObjectExtendedLimitInformation, ref info,
                    Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>(), IntPtr.Zero))
                throw new InvalidOperationException(
                    $"QueryInformationJobObject 失败，Win32Error={Marshal.GetLastWin32Error()}");
            return (info.BasicLimitInformation.LimitFlags & JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE) != 0;
        }
    }

    /// <summary>当前挂载在回收作业内的全部进程 PID（单测用：验证进程确实入作业）。</summary>
    public static int[] GetAssignedProcessIds()
    {
        var job = _job.Value;
        const int headerSize = 8; // JOBOBJECT_BASIC_PROCESS_ID_LIST 头两个 DWORD（Assigned/InList 计数）
        var capacity = 16;
        var buf = Marshal.AllocHGlobal(headerSize + sizeof(long) * capacity);
        try
        {
            // 容量不足时本次调用失败，但 NumberOfAssignedProcesses 会写回实际需求量
            QueryInformationJobObjectRaw(job, JobObjectBasicProcessIdList, buf,
                headerSize + sizeof(long) * capacity, IntPtr.Zero);
            var need = Marshal.ReadInt32(buf, 0);
            if (need > capacity)
            {
                Marshal.FreeHGlobal(buf);
                capacity = need;
                buf = Marshal.AllocHGlobal(headerSize + sizeof(long) * capacity);
            }
            if (!QueryInformationJobObjectRaw(job, JobObjectBasicProcessIdList, buf,
                    headerSize + sizeof(long) * capacity, IntPtr.Zero))
                throw new InvalidOperationException(
                    $"QueryInformationJobObject(PID 列表) 失败，Win32Error={Marshal.GetLastWin32Error()}");
            var count = Marshal.ReadInt32(buf, 4);
            var ids = new int[count];
            for (var i = 0; i < count; i++)
                ids[i] = (int)Marshal.ReadInt64(buf, headerSize + sizeof(long) * i);
            return ids;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }
}
