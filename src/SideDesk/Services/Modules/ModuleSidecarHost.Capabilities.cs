using System;
using System.Collections.Generic;
using System.Linq;

namespace SideDesk.Services.Modules;

/// <summary>
/// <see cref="ModuleSidecarHost"/> 的**握手能力面**分片（从主文件拆出：check-ui-decoupling.ps1 的巨类只减不增）。
///
/// <para>拆出的是「模块在 initialize 里报了什么 + 谁来校验」这一整块：三个声明属性（capabilities /
/// provides / supersedes）、校验钩子、以及解析第一帧的私有类型与工具。它们彼此耦合、与帧泵/调用路径无关，
/// 所以是能整体移动的最小闭合。</para>
/// </summary>
public sealed partial class ModuleSidecarHost
{
    /// <summary>握手期等待模块第一帧 initialize 的信箱（ADR-0018 §3：模块必须先发它）。非 null 仅限握手窗口。</summary>
    private volatile TaskCompletionSource<InitFrame>? _initAwaiter;

    /// <summary>
    /// 模块第一帧 initialize 的载荷（ADR-0018 §3：模块 id、协议版本、声明/提供/接管的能力）。
    /// Id 是该请求的 wire id，宿主的 result 回包要原样带回。
    /// </summary>
    private sealed record InitFrame(
        string Id, string? ProtocolVersion, string? ModuleId,
        IReadOnlyList<string> Capabilities, IReadOnlyList<string> Provides,
        IReadOnlyList<string> Supersedes);

    /// <summary>模块在 initialize 里声明的能力（消费面）；注册表校验见 <see cref="CapabilityValidator"/>。</summary>
    public IReadOnlyList<string> DeclaredCapabilities { get; private set; } = Array.Empty<string>();

    /// <summary>模块在 initialize 里声明提供的能力（provides）。</summary>
    public IReadOnlyList<string> ProvidedCapabilities { get; private set; } = Array.Empty<string>();

    /// <summary>模块在 initialize 里声明**接管**的能力（supersedes，ADR-0019 §3）：需用户确认方生效。</summary>
    public IReadOnlyList<string> DeclaredSupersedes { get; private set; } = Array.Empty<string>();

    /// <summary>
    /// 能力子集校验钩子（ADR-0018 §3 / ADR-0019 §2）：握手末尾（转 Ready 前）调用，
    /// 抛出的 <see cref="ModuleSidecarException"/> 走既有失败路径（回收进程、不留孤儿）。
    /// 宿主不知道注册表——由调用方（如 PomodoroModuleService）接到 CapabilityRegistry。
    /// 三个参数依次是 capabilities / provides / supersedes（ADR-0019 §3 接管声明）。
    /// </summary>
    public Action<IReadOnlyList<string>, IReadOnlyList<string>, IReadOnlyList<string>>? CapabilityValidator { get; set; }

    /// <summary>从 initialize 请求帧提取载荷（在 OnRequest 线程上做，避免 JsonElement 出借用期问题）。</summary>
    private static InitFrame ParseInitFrame(System.Text.Json.JsonElement root)
    {
        var id = root.TryGetProperty("id", out var i) && i.ValueKind == System.Text.Json.JsonValueKind.String
            ? i.GetString() ?? "" : "";
        var p = root.TryGetProperty("params", out var pp) ? pp : default;

        string? pv = null, mid = null;
        if (p.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            if (p.TryGetProperty("protocolVersion", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String)
                pv = v.GetString();
            if (p.TryGetProperty("moduleId", out var m) && m.ValueKind == System.Text.Json.JsonValueKind.String)
                mid = m.GetString();
        }
        return new InitFrame(id, pv, mid, ReadStringArray(p, "capabilities"), ReadStringArray(p, "provides"),
            ReadStringArray(p, "supersedes"));
    }

    private static IReadOnlyList<string> ReadStringArray(System.Text.Json.JsonElement p, string name)
    {
        if (p.ValueKind != System.Text.Json.JsonValueKind.Object
            || !p.TryGetProperty(name, out var arr) || arr.ValueKind != System.Text.Json.JsonValueKind.Array)
            return Array.Empty<string>();
        return arr.EnumerateArray()
            .Where(e => e.ValueKind == System.Text.Json.JsonValueKind.String)
            .Select(e => e.GetString()!)
            .ToList();
    }
}
