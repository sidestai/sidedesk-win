using System.Diagnostics;

namespace DshSidecar;

/// <summary>
/// DSH 桌面版探测/激活（contracts/dsh/v1 所有权：探测与激活在模块侧）。
///
/// <para><b>安装判据</b>：双路——PATH 扫 dsh.cmd，未命中再探已知安装目录
/// <c>%LOCALAPPDATA%\Programs\DeepSeek Harness\resources\runtime\cli\bin</c>。
/// 与网关侧 <c>gateway/src/registry.ts</c> 的 resolveDirs **互为镜像**，改动两处同步。</para>
///
/// <para><b>运行判据</b>：按进程名找 DeepSeek Harness（Electron 主进程与 node 模式子进程同名，
/// 故再认主窗口句柄——只有 GUI 主进程有）。安装器不加 PATH 也探得到（双路）。</para>
///
/// <para><b>激活</b>：深链 <c>dsh://open</c>（UseShellExecute）——DSH GUI 单实例，
/// 二次启动即聚焦；CLI/ACP 子进程不受影响。</para>
/// </summary>
internal sealed class DshLocator
{
    /// <summary>启动器文件名（安装器可选写入用户 PATH；双路解析的第二路按已知安装目录兜底）。</summary>
    public const string LauncherFileName = "dsh.cmd";

    /// <summary>DSH 桌面版进程名（Electron 主/子进程同名）。</summary>
    public const string ProcessName = "DeepSeek Harness";

    /// <summary>可测接缝（ADR-0003 模式：必须是属性——ref 程序集剥字段）。CI 无 DSH，测试注入假结果。</summary>
    internal static Func<string?> InstalledPathProvider { get; set; } = FindLauncher;
    internal static Func<bool> GuiRunningProvider { get; set; } = DetectGuiRunning;
    internal static Action<string> Launcher { get; set; } = OpenDeepLink;

    /// <summary>
    /// 测试注入第二通道（CI 无 DSH）：设 <c>DSH_SIDECAR_INJECT</c> 为 JSON
    /// <c>{"state":"running","detail":"…"}</c> 即跳过真实探测/激活，scan/open 只回注入态。
    /// 仅测试宿主使用，生产不设该变量。
    /// </summary>
    internal static string? InjectedJson => Environment.GetEnvironmentVariable("DSH_SIDECAR_INJECT");

    /// <summary>dsh.scan：探测安装与运行态（只读，无副作用）。</summary>
    public DshOutcome Scan()
    {
        var injected = FromInject();
        if (injected != null) return injected;
        return Probe(detail: null);
    }

    /// <summary>dsh.open：启动/聚焦（深链）。失败抛领域错误 1003；注入态只回 State 不真启动。</summary>
    public DshOutcome Open()
    {
        var injected = FromInject();
        if (injected != null) return injected;

        if (InstalledPathProvider() == null)
            return new DshOutcome("not_installed", null, "启动器未找到（PATH 与已知安装目录双路皆空）");
        try
        {
            Launcher("dsh://open");
        }
        catch (Exception ex)
        {
            throw new DshDomainException(1003, "activation_failed", "@dsh.errorActivation", ex.Message);
        }
        // 激活是异步的（GUI 冷启秒级）——本帧按当前实况回，事件流随后补真实跃迁
        return Probe(detail: "已发送 dsh://open");
    }

    /// <summary>实况探测：装没装 → 在不在跑。</summary>
    private DshOutcome Probe(string? detail)
    {
        var exe = InstalledPathProvider();
        if (exe == null)
            return new DshOutcome("not_installed", null, detail ?? "启动器未找到（PATH 与已知安装目录双路皆空）");
        var running = GuiRunningProvider();
        return new DshOutcome(running ? "running" : "stopped", exe, detail);
    }

    /// <summary>注入态解析：合法 JSON 且带 state 才生效，否则回落实况。</summary>
    private DshOutcome? FromInject()
    {
        var raw = InjectedJson;
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(raw);
            var state = doc.RootElement.GetProperty("state").GetString();
            if (string.IsNullOrEmpty(state)) return null;
            string? exe = doc.RootElement.TryGetProperty("exePath", out var e) ? e.GetString() : null;
            string? detail = doc.RootElement.TryGetProperty("detail", out var d) ? d.GetString() : null;
            return new DshOutcome(state!, exe, detail ?? "injected");
        }
        catch
        {
            return null;   // 注入串坏了不炸协议，回落实况
        }
    }

    /// <summary>安装双路：PATH 各目录 → 已知安装目录（判据与网关 registry.resolveDirs 镜像）。</summary>
    private static string? FindLauncher()
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = Path.Combine(dir, LauncherFileName);
            if (File.Exists(candidate)) return candidate;
        }
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var known = Path.Combine(localAppData, "Programs", "DeepSeek Harness",
            "resources", "runtime", "cli", "bin", LauncherFileName);
        return File.Exists(known) ? known : null;
    }

    /// <summary>GUI 运行判定：同名进程里认主窗口句柄（node 模式子进程没有窗口）。</summary>
    private static bool DetectGuiRunning()
    {
        try
        {
            foreach (var p in Process.GetProcessesByName(ProcessName))
            {
                using (p)
                {
                    if (p.MainWindowHandle != IntPtr.Zero) return true;
                }
            }
        }
        catch
        {
            // 进程表读不到（权限/已退出竞态）→ 按不在跑，下一次 scan 再看
        }
        return false;
    }

    private static void OpenDeepLink(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
}

/// <summary>一次探测/激活的落点（方法 result 与事件 payload 的双投影来源）。</summary>
internal sealed record DshOutcome(string State, string? ExePath, string? Detail)
{
    /// <summary>方法回包（契约 dshState：state 必带，exePath/version 可选——null 字段不出现，避免 schema 违约）。</summary>
    public object ToMethodResult() => ExePath == null ? new { state = State } : new { state = State, exePath = ExePath };

    /// <summary>事件 payload（契约 events.state：state 必带，detail 可选）。</summary>
    public object ToEventPayload() => Detail == null ? new { state = State } : new { state = State, detail = Detail };
}

/// <summary>模块领域异常（与 PomodoroSidecar 的 SidecarDomainException 同形，ADR-0018 §6 data 三约定）。</summary>
internal sealed class DshDomainException(int code, string kind, string userMessage, string? detail = null)
    : Exception(detail ?? kind)
{
    public int Code { get; } = code;
    public string Kind { get; } = kind;
    public string UserMessage { get; } = userMessage;
}
