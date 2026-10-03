using System;
using System.Collections.Generic;
using SideDesk.Services;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>
/// 系统监控卡片的数据源：把 <see cref="SystemMetricsService"/> 的采样映射成绑定路径。
///
/// <para><b>文本格式逐字照搬自 <c>NativeModePanel</c> 的原实现</b>（<c>CpuText</c>/<c>MemText</c>/<c>NetText</c>
/// 及其 ToolTip 与两个格式化函数），因为 P1 的验收包含"外观人工逐项核对" —— 迁移不改变显示内容，
/// 只改变"内容从哪来"。只有图标+数字+单位，没有需要翻译的词。</para>
///
/// <para><b>订阅生命周期</b>：构造即订阅进程级单例，<see cref="Dispose"/> 退订。
/// 原实现是在面板的 Loaded/Unloaded 里订阅退订；现在改为"卡片视图在，订阅在" ——
/// 这是 ADR-0018 §5「只为激活项订阅」的第一步。</para>
/// </summary>
public sealed class SystemMetricsSource : IUiDataSource, IDisposable
{
    private bool _disposed;

    // 网络卡显示模式：false=实时速率，true=今日累计总流量（点击切换，仅会话内内存态）。
    // 状态归数据源而非宿主面板 —— 卡片视图在，状态在；视图重建不丢切换。
    private bool _netShowTotal;

    private readonly SystemMetricsService _service;

    /// <param name="service">采样服务；默认经组合根取用（ADR-0025），测试可传替身</param>
    public SystemMetricsSource(SystemMetricsService? service = null)
    {
        _service = service ?? Composition.AppContainer.Resolve<SystemMetricsService>();
        _service.MetricsChanged += OnChanged;
    }

    /// <inheritdoc />
    public event Action? Changed;

    private void OnChanged(SystemMetrics _) => Changed?.Invoke();

    /// <summary>网络卡点击（声明里的 <c>system-monitor.netToggle</c> 动作）：在 实时速率 / 今日累计总流量 间切换并立即重求值。</summary>
    public void ToggleNetTotal()
    {
        _netShowTotal = !_netShowTotal;
        Changed?.Invoke();
    }

    public bool TryGet(string path, out object? value)
    {
        value = null;
        if (!path.StartsWith("metrics.", StringComparison.Ordinal)) return false;
        var m = _service.Last;

        value = path switch
        {
            "metrics.cpuText" => CpuText(m),
            "metrics.cpuTip" => CpuTip(m),
            "metrics.memText" => MemText(m),
            "metrics.memTip" => MemTip(m),
            "metrics.netText" => NetText(m),
            "metrics.netTip" => NetTip(m),
            _ => null
        };
        return value != null;
    }

    // ---- 与原实现逐字一致的格式化 ----

    private static string CpuText(SystemMetrics? m) => m == null || m.CpuPercent < 0 ? "🖥 --" : $"🖥 {m.CpuPercent:0}%";
    private static string CpuTip(SystemMetrics? m) => m == null || m.CpuPercent < 0 ? "CPU --" : $"CPU {m.CpuPercent:0}%";
    private static string MemText(SystemMetrics? m) => m == null || m.MemoryTotalBytes == 0 ? "🧠 --" : $"🧠 {m.MemoryPercent}%";

    private static string MemTip(SystemMetrics? m) => m == null || m.MemoryTotalBytes == 0
        ? "RAM --"
        : $"{FormatMemGB(m.MemoryUsedBytes)} / {FormatMemGB(m.MemoryTotalBytes)} ({m.MemoryPercent}%)";

    private string NetText(SystemMetrics? m) => m == null ? "🌐 --"
        : _netShowTotal ? $"🌐 {FormatNetTotal(m.NetTotalDownBytes + m.NetTotalUpBytes)}"
                        : $"🌐 {FormatNetRate(m.NetDownBytesPerSec + m.NetUpBytesPerSec)}/s";

    private string NetTip(SystemMetrics? m) => m == null ? "NET --"
        : _netShowTotal ? $"Σ ↓ {FormatNetTotal(m.NetTotalDownBytes)}  ↑ {FormatNetTotal(m.NetTotalUpBytes)}"
                        : $"↓ {FormatNetRate(m.NetDownBytesPerSec)}/s  ↑ {FormatNetRate(m.NetUpBytesPerSec)}/s";

    private static string FormatMemGB(ulong bytes) => $"{bytes / 1073741824.0:0.0} GB";

    /// <summary>字节/秒 速率格式化：不足 1KB 显示 0K，KB 级取整，MB 级一位小数。</summary>
    private static string FormatNetRate(double bytesPerSec)
    {
        if (bytesPerSec < 1024) return "0K";
        if (bytesPerSec < 1048576) return $"{bytesPerSec / 1024:0}K";
        return $"{bytesPerSec / 1048576:0.0}M";
    }

    /// <summary>总流量格式化：无 /s 后缀（与速率区分），K/M 取整、G 级一位小数。</summary>
    private static string FormatNetTotal(double bytes)
    {
        if (bytes < 1048576) return $"{bytes / 1024:0}K";
        if (bytes < 1073741824) return $"{bytes / 1048576:0.0}M";
        return $"{bytes / 1073741824:0.0}G";
    }

    /// <summary>数据源可声明的全部路径（供测试断言"卡片引用的路径都有人提供"）。</summary>
    public static IReadOnlyCollection<string> Paths { get; } = new[]
    {
        "metrics.cpuText", "metrics.cpuTip", "metrics.memText", "metrics.memTip",
        "metrics.netText", "metrics.netTip"
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _service.MetricsChanged -= OnChanged;
        Changed = null;
    }
}
