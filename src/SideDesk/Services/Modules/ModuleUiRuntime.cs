using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using SideDesk.Models;

namespace SideDesk.Services.Modules;

/// <summary>
/// 第三方模块的 UI 宿主侧运行器（#657 批 2）：起模块运行时、订阅 <c>ui.declare</c> 声明与
/// <c>state</c> 事件，持有**最新声明文本**与**状态包**。
///
/// <para><b>为什么不在这里校验/渲染</b>：服务层不得反向依赖 UI（方向门禁）。这里只把声明文本与
/// 状态数据摆好，白名单校验与渲染在 UI 层（<c>UiCardHost.LoadFromText</c>）。</para>
///
/// <para><b>授权</b>：第三方模块的授权种子为 <c>null</c>（不种子）——缺省 undecided = 运行期能力调用恒拒
/// （fail-closed，ADR-0019）。本运行器只负责起进程与投影数据，不代替授权。</para>
/// </summary>
public sealed class ModuleUiRuntime : IDisposable
{
    private readonly string _moduleId;
    private readonly string _exePath;
    private readonly Dictionary<string, object?> _state = new(StringComparer.Ordinal);
    private ModuleSidecarHost? _host;
    private ModuleRuntimePool? _pool;
    private int _started;
    private volatile bool _disposed;

    private static readonly Dictionary<string, ModuleUiRuntime> ByCard =
        new(StringComparer.Ordinal);
    private static readonly object Gate = new();

    /// <summary>
    /// 测试缝隙（ADR-0003 模式：属性形态——ref 程序集剥字段）：只替掉"按清单 <c>entry</c> 起进程"这一步。
    ///
    /// <para><b>为什么需要</b>：真模块是**自包含可执行文件**，与本类的构造约定一致；而契约测试里的假模块
    /// 是**脚本宿主**（<c>powershell.exe</c> + 脚本参数），清单的 <c>entry</c> 表达不了"带参数启动"。
    /// 与其为测试把参数注入能力加进产品面（那会扩大不可信清单的影响面），不如在这里换掉构造。
    /// 不影响 <see cref="Exists"/> 的判定——入口文件仍须真的落在模块目录里。</para>
    /// </summary>
    internal static Func<ModuleSidecarHost>? HostFactory;

    /// <summary>
    /// 一枚挂载面一枚运行器（键 = 挂载面键；跨重绘复用，避免每次渲染重生边车，#708 泛化）。
    /// 卡片用 <see cref="ForCard"/>（键带 <c>card:</c> 前缀）；工具面板/悬浮窗用
    /// <see cref="ForSurface"/>（键带各自前缀，由容器类定义）。
    /// 挂载面清退时由 <see cref="Retreat"/> 归还。
    /// </summary>
    public static ModuleUiRuntime ForSurface(string surfaceKey, ModuleManifest manifest)
    {
        lock (Gate)
        {
            if (ByCard.TryGetValue(surfaceKey, out var hit)) return hit;
            var rt = new ModuleUiRuntime(manifest);
            ByCard[surfaceKey] = rt;
            return rt;
        }
    }

    /// <summary>卡片挂载面入口（键 = <c>card:</c> + 卡片项 Id）。</summary>
    public static ModuleUiRuntime ForCard(string cardId, ModuleManifest manifest) =>
        ForSurface(CardPrefix + cardId, manifest);

    /// <summary>卡片面键前缀：<see cref="RetreatAll" /> 只撤退卡片面，不连带工具/悬浮窗。</summary>
    public const string CardPrefix = "card:";

    /// <summary>挂载面键的形态与模块 id 之间的分隔符（`tool:&lt;id&gt;`）——单实例注册表与
    /// <see cref="ForSurface"/> 共用这一个口径，两处各写一遍必然漂移。</summary>
    public const string SurfaceKeySeparator = ":";

    /// <summary>单个挂载面撤退：释放运行器并摘出注册表（工具面板/悬浮窗关闭时用）。</summary>
    public static void Retreat(string surfaceKey)
    {
        ModuleUiRuntime? rt;
        lock (Gate)
        {
            if (!ByCard.TryGetValue(surfaceKey, out rt)) return;
            ByCard.Remove(surfaceKey);
        }
        rt?.Dispose();
    }

    /// <summary>面板不可见 → 卡片面整体撤退：只清 <c>card:</c> 前缀的运行器（#708：工具/悬浮窗的
    /// 生命周期属于各自容器，不随侧栏可见性联动），卡片下次构建重新懒激活。</summary>
    public static void RetreatAll()
    {
        List<ModuleUiRuntime> cards;
        lock (Gate)
        {
            cards = new List<ModuleUiRuntime>();
            var staleKeys = new List<string>();
            foreach (var kv in ByCard)
            {
                if (!kv.Key.StartsWith(CardPrefix, System.StringComparison.Ordinal)) continue;
                cards.Add(kv.Value);
                staleKeys.Add(kv.Key);
            }
            foreach (var key in staleKeys) ByCard.Remove(key);
        }
        foreach (var rt in cards) rt.Dispose();
    }

    /// <summary>构造（不启动）。<paramref name="manifest"/> 来自已装模块清单。</summary>
    public ModuleUiRuntime(ModuleManifest manifest)
    {
        _moduleId = manifest.Id;
        _exePath = Path.Combine(manifest.SourceDirectory ?? "", manifest.Entry);
    }

    /// <summary>模块 id。</summary>
    public string ModuleId => _moduleId;

    /// <summary>声明或数据变化（**后台线程**触发；订阅方自行切 UI 线程）。</summary>
    public event Action? Changed;

    /// <summary>最新的 <c>sideui/v1</c> 声明文本（未声明/未启动 = null）。</summary>
    public string? Declaration { get; private set; }

    /// <summary>状态包取值（模块 <c>state</c> 事件 payload 的顶层键）。</summary>
    public bool TryGetState(string key, out object? value) => _state.TryGetValue(key, out value);

    /// <summary>模块产物是否存在（不存在则卡片只显示降级提示）。</summary>
    public bool Exists => File.Exists(_exePath);

    /// <summary>起边车并完成握手（幂等）。失败抛 <see cref="ModuleSidecarException"/>。</summary>
    public async Task EnsureStartedAsync(int handshakeTimeoutMs = 15000)
    {
        if (Interlocked.CompareExchange(ref _started, 1, 0) == 1 && _host != null) return;
        if (!Exists)
            throw new ModuleSidecarException(SidecarFailureKind.SidecarSpawnFailed,
                $"模块产物缺失：{_exePath}", recoverable: true);

        var pool = ModuleRuntimePool.Current;
        var host = pool.Acquire<ModuleSidecarHost>(new ModuleRuntimeSpec
        {
            ModuleId = _moduleId,
            Tier = ModuleTrustTier.Trusted,
            // 第三方模块不种子授权（null = 未决 = 调用期恒拒，fail-closed，ADR-0019）
            SeedGrantFamilies = null,
            Create = () =>
            {
                var h = HostFactory != null
                    ? HostFactory()
                    : new ModuleSidecarHost(_exePath, "", Path.GetDirectoryName(_exePath));
                h.UiDeclared += OnUiDeclared;
                h.EventReceived += OnEvent;
                return h;
            },
        });
        try
        {
            host.SubscribeTopic("state");
            await host.StartAsync(handshakeTimeoutMs).ConfigureAwait(false);
        }
        catch
        {
            pool.Release(host);
            throw;
        }
        _pool = pool;
        _host = host;
    }

    /// <summary>
    /// 把卡片上的动作名下发给模块（模块未就绪即尝试拉起）。边界失败不抛给 UI。
    ///
    /// <para><paramref name="value"/> 是**带值动作**的值（`TextBox` 的 submit/input 过来的文本，
    /// #667）。形状定成中性的 <c>{"value": "…"}</c>——宿主不替模块规定业务字段名，
    /// 模块自己取（如 Vcode 的 `dsh.ask` 读它当提示词）。无值动作不发 params，与既有模块零差异。</para>
    /// </summary>
    public async Task InvokeAsync(string action, string? value = null)
    {
        if (_disposed) return;
        if (_host == null)
        {
            try { await EnsureStartedAsync().ConfigureAwait(false); }
            catch { return; }   // 静默: 拉起失败的原因已进日志（EnsureStartedAsync 抛出的边界失败随调用点留痕）
        }
        try { await InvokeWithResultAsync(action, value).ConfigureAwait(false); }
        catch (ModuleSidecarException) { return; }   // 静默: 边界失败经 Exited/超时路径显形，此层保持面向 UI 卡片的静默口径
    }

    /// <summary>
    /// 下发动作并取回**终态回复**（模块未就绪即尝试拉起）。边界失败抛
    /// <see cref="ModuleSidecarException"/>（与 <see cref="InvokeAsync"/> 的静默口径不同——
    /// 调用桥 #742 需要明确终态，不能把「进程死了」当成「没回话」）。
    /// </summary>
    /// <returns>模块终态回复（业务失败经 <see cref="ModuleReply.IsError"/> 呈现，不抛）。无值动作传 null。</returns>
    public async Task<ModuleReply?> InvokeWithResultAsync(string action, string? value = null)
    {
        if (_disposed) return null;
        var host = _host;
        if (host == null)
        {
            try { await EnsureStartedAsync().ConfigureAwait(false); }
            catch { return null; }   // 静默: 拉起失败的原因已进日志，返回 null 让调用桥走引导
            host = _host;
            if (host == null) return null;
        }
        return await host.InvokeAsync(action, value == null ? null : new { value }).ConfigureAwait(false);
    }

    /// <summary>
    /// 给模块发一帧 `ui.lifecycle` 通知（#774）：opened / focused / closed。
    ///
    /// <para>**只发不收**：通知帧没有 id，模块回了也会被当残缺帧丢弃（协议 §一 硬规则 3）。
    /// 边车未起/已退时静默返回 false——窗口可能在边车死后才关闭（撤退顺序），那不是错误。</para>
    /// </summary>
    /// <param name="surface">挂载面 token（`"tool"` / `"overlay"`）。</param>
    /// <param name="evt">生命周期事件名。</param>
    /// <param name="activation">深度链接载荷（仅 opened/focused 可能带）；null = 不带该字段。</param>
    internal bool NotifyLifecycle(string surface, string evt, System.Text.Json.JsonElement? activation)
    {
        var host = _host;
        if (host == null) return false;
        var payload = new Dictionary<string, object?>
        {
            ["surface"] = surface,
            ["event"] = evt,
        };
        if (activation.HasValue) payload["activation"] = activation.Value;
        host.SendNotification("ui.lifecycle", payload);
        return true;
    }

    /// <summary>声明帧（后台线程）：换掉最新声明并通知。</summary>
    private void OnUiDeclared(string yaml)
    {
        Declaration = yaml;
        Changed?.Invoke();
    }

    /// <summary>state 事件（后台线程）：把 payload 顶层键摊进状态包并通知。internal = 测试接缝（ADR-0003）。</summary>
    internal void OnEvent(string topic, JsonElement? payload)
    {
        if (topic != "state" || payload is not { } pl || pl.ValueKind != JsonValueKind.Object) return;
        lock (_state)
        {
            foreach (var p in pl.EnumerateObject())
                _state[p.Name] = Convert(p.Value);
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// JSON 值 → 状态包可用的形状（**只摊一层**，与声明的绑定词表对齐）。
    ///
    /// <para>标量：字符串/整数/浮点/布尔。数组：<c>List&lt;object?&gt;</c>，每项再按同一规则转
    /// ——声明里的 <c>Repeat</c> 靠它铺开（引擎的 messages/tools/plan 这类**结构化进度**就该这么进卡片，
    /// 而不是压成一句话塞进 <c>statusText</c>）。对象：<c>Dictionary&lt;string, object?&gt;</c>，
    /// 值是标量（**再深一层不摊**——绑定词表只有一层，摊了也没法用；需要更深的形状说明该收进数组）。</para>
    /// </summary>
    internal static object? Convert(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString(),
        // 显式转 object：否则 switch 会把各分支统一成 double，整数也被当浮点返回
        JsonValueKind.Number => v.TryGetInt64(out var l) ? (object)l : v.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Array => v.EnumerateArray().Select(Convert).ToList(),
        JsonValueKind.Object => v.EnumerateObject().ToDictionary(p => p.Name, p => Convert(p.Value), StringComparer.Ordinal),
        _ => null,
    };

    /// <summary>归还运行时给池（释放由池统一做，ADR-0027）。幂等。</summary>
    public void Dispose()
    {
        _disposed = true;
        if (_host == null) return;
        (_pool ?? ModuleRuntimePool.Current).Release(_host);
        _host = null;
        _pool = null;
    }
}
