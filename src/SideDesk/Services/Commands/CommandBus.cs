using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using SideDesk.Framework;

namespace SideDesk.Services.Commands;

/// <summary>
/// 统一命令总线（ADR-0031，#384 P1）：任意提供方（native 插件 / HTML 插件 / sidecar 模块 / 宿主）
/// 把命令注册到统一目录，任意调用方按全名 <c>provider.command</c> 横向调用——跨语言、无需代码引用。
///
/// <para><b>与 <see cref="Modules.ModuleApiBus"/> 的关系</b>：两者共存、零迁移。ModuleApiBus 是
/// 「模块消费宿主能力」的授权通道（handler 表启动期只读，ADR-0019 §2）；本总线是「提供方互相横向调用」
/// 的注册中心（动态注册/注销，落地 ADR-0019 §3 的 <c>provides</c> 半部）。判据与审计各自独立。</para>
///
/// <para><b>防护</b>：hop 深度（互调环，默认 4）+ per-provider 在飞上限（默认 16）+ 全量审计
/// （RuntimeLog 分类 <c>Commands</c>）+ 超时（默认 10s，CancellationToken + WhenAny 双保险）。</para>
///
/// <para>线程安全：注册/注销/调用可并发（ConcurrentDictionary，调用拿快照）；provider 移除时
/// 在飞调用收到取消并以 <c>provider_gone</c>（4104）终态完成——「走到终点必有终态」与
/// ModuleSidecarHost pending 表同一硬规则。</para>
/// </summary>
public sealed class CommandBus
{
    /// <summary>命令调用结果：Ok=false 时 ErrorCode/ErrorMessage 见本类错误码注释。</summary>
    public sealed record CommandResult(bool Ok, object? Result = null, int ErrorCode = 0, string ErrorMessage = "")
    {
        public static CommandResult Success(object? result = null) => new(true, result);
        public static CommandResult Fail(int code, string message) => new(false, null, code, message);
    }

    // 错误码段（与 ModuleApiBus 的 2xxx 段不重叠）：
    // 3001 = name_invalid（短名/providerId 非法或冒充保留前缀）
    // 3002 = not_authorized（调用方无权调该命令——P2 细粒度鉴权接入点）
    // 4101 = timeout（超时）
    // 4102 = hop_limit（互调环深度超限）
    // 4103 = busy（per-provider 在飞超限）
    // 4104 = provider_gone（提供方已注销）
    // -32601 = command_not_found / -32603 = handler 内部错误（沿用 JSON-RPC 惯例码）

    /// <summary>providerId 与命令短名的合法形态（沿用 ADR-0019 §4 的 kebab 约定）。</summary>
    private static readonly Regex NamePattern = new("^[a-z][a-z0-9-]{0,63}$", RegexOptions.Compiled);

    /// <summary>保留前缀：仅宿主自身（CommandProviderKind.Host）可注册。</summary>
    public const string HostProviderId = "host";

    /// <summary>互调环防护：A→B→A→… 深度超过此值拒绝（4102）。</summary>
    public const int MaxHopDepth = 4;

    /// <summary>单 provider 同时在飞的调用上限（防单个提供方拖垮审计与线程池）。</summary>
    public const int MaxInFlightPerProvider = 16;

    /// <summary>调用上下文里的当前跳数（AsyncLocal：跨 await 流动，finally 恢复——同一次顶层调用的嵌套调用共享深度）。</summary>
    private static readonly AsyncLocal<int> _hop = new();

    private sealed class ProviderEntry
    {
        public required CommandProviderKind Kind;
        public Modules.ModuleTrustTier Tier;
        public readonly ConcurrentDictionary<string, CommandDeclaration> Commands = new(StringComparer.Ordinal);
        public int InFlight;
        public readonly ConcurrentDictionary<Guid, CancellationTokenSource> PendingCts = new();
    }

    private readonly ConcurrentDictionary<string, ProviderEntry> _providers = new(StringComparer.Ordinal);

    /// <summary>
    /// 派生 provider 侧句柄（宿主加载插件/模块后调用，交给提供方）。
    /// providerId 非法（正则不过）或非 Host 方冒充 <c>host</c> 前缀 → 抛
    /// <see cref="ArgumentException"/>（接线处自行 catch 记日志，不阻断其余插件加载）。
    /// </summary>
    public ICommandRegistry CreateRegistry(string providerId, CommandProviderKind kind, Modules.ModuleTrustTier tier)
    {
        if (!NamePattern.IsMatch(providerId) || (providerId == HostProviderId && kind != CommandProviderKind.Host))
            throw new ArgumentException($"命令提供方 id 非法或冒充保留前缀：{providerId}（kind={kind}）");
        return new ProviderRegistry(this, providerId, kind, tier);
    }

    /// <summary>
    /// 批量注销一个 provider（插件 OnUnloaded / 模块退出 / WebView 销毁时由宿主调用）：
    /// 摘除目录 + 取消在飞调用（handler 尽快退出，以 4104 provider_gone 终态完成）。
    /// 幂等：未注册的 providerId 静默返回。
    /// </summary>
    public void RemoveProvider(string providerId)
    {
        if (!_providers.TryRemove(providerId, out var entry)) return;
        foreach (var (_, cts) in entry.PendingCts)
            try { cts.Cancel(); } catch { } // 静默: CTS 已释放/已取消，Cancel 幂等无需上报
        RuntimeLog.Info("Commands", $"[bus] 注销 provider={providerId}（命令 {entry.Commands.Count} 条，在飞 {entry.PendingCts.Count} 已取消）");
    }

    /// <summary>命令目录（可选按 provider 过滤；list/describe 与 CLI 用）。</summary>
    public IReadOnlyList<CommandDescriptor> List(string? providerId = null)
    {
        IEnumerable<KeyValuePair<string, ProviderEntry>> source =
            providerId != null && _providers.TryGetValue(providerId, out var single)
            ? new[] { new KeyValuePair<string, ProviderEntry>(providerId, single) }
            : _providers;
        return source
            .SelectMany(kv => kv.Value.Commands.Select(c => new CommandDescriptor(
                c.Key, kv.Key, kv.Value.Kind, kv.Value.Tier, c.Value.Description, c.Value.ParamsSchema)))
            .OrderBy(d => d.FullName, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>查单条命令目录项；不存在返回 null。</summary>
    public CommandDescriptor? Describe(string fullName)
    {
        var (providerId, _) = SplitFullName(fullName);
        if (providerId == null || !_providers.TryGetValue(providerId, out var entry)) return null;
        var shortName = fullName[(providerId.Length + 1)..];
        return entry.Commands.TryGetValue(shortName, out var cmd)
            ? new CommandDescriptor(shortName, providerId, entry.Kind, entry.Tier, cmd.Description, cmd.ParamsSchema)
            : null;
    }

    /// <summary>
    /// 路由一次横向调用。调用全链路不抛（错误走 <see cref="CommandResult"/>），
    /// 每次调用（含拒绝）都落审计日志。
    /// </summary>
    /// <param name="callerId">调用方 providerId（审计与 P2 鉴权判据；宿主侧调用传 <c>host</c>）。</param>
    /// <param name="command">命令全名 provider.command。</param>
    /// <param name="args">调用参数（JSON 对象；null 视为空对象，与 ModuleApiBus 同容错）。</param>
    /// <param name="timeoutMs">超时预算（CancellationToken + WhenAny 双保险）。</param>
    public async Task<CommandResult> InvokeAsync(string callerId, string command, JsonElement? args, int timeoutMs = 10_000)
    {
        // 1) 互调环深度（A→B→A… 每层 InvokeAsync 使深度 +1）
        var depth = _hop.Value;
        if (depth > MaxHopDepth)
        {
            RuntimeLog.Info("Commands", $"[bus] 拒绝 {callerId} → {command}（hop_limit：深度 {depth} > {MaxHopDepth}）");
            return CommandResult.Fail(4102, $"hop_limit: depth {depth} > {MaxHopDepth}");
        }

        // 2) 解析与查表
        var (providerId, shortName) = SplitFullName(command);
        if (providerId == null || !_providers.TryGetValue(providerId, out var entry)
            || !entry.Commands.TryGetValue(shortName, out var declaration))
        {
            RuntimeLog.Info("Commands", $"[bus] 拒绝 {callerId} → {command}（command_not_found）");
            return CommandResult.Fail(-32601, $"command_not_found: {command}");
        }

        // 3) per-provider 在飞上限
        if (Interlocked.Increment(ref entry.InFlight) > MaxInFlightPerProvider)
        {
            Interlocked.Decrement(ref entry.InFlight);
            RuntimeLog.Info("Commands", $"[bus] 拒绝 {callerId} → {command}（busy：provider {providerId} 在飞超 {MaxInFlightPerProvider}）");
            return CommandResult.Fail(4103, $"busy: provider {providerId} exceeded {MaxInFlightPerProvider} in-flight calls");
        }

        var callId = Guid.NewGuid();
        using var cts = new CancellationTokenSource(timeoutMs);
        entry.PendingCts[callId] = cts;
        _hop.Value = depth + 1;
        try
        {
            var handlerTask = InvokeHandlerAsync(declaration, args, cts.Token);
            var winner = await Task.WhenAny(handlerTask, Task.Delay(Timeout.Infinite, cts.Token)).ConfigureAwait(false);
            if (winner != handlerTask)
            {
                // 超时：尽力通知 handler 退出（cts 构造已带时限，此处 Cancel 是对不读 token 的兜底重申）；
                // handlerTask 仍在飞——挂观察器消费其异常，避免 UnobservedTaskException
                try { cts.Cancel(); } catch { } // 静默: 清理类操作幂等，失败无需上报
                _ = handlerTask.ContinueWith(
                    t => RuntimeLog.Info("Commands", $"[bus] 超时后 handler 仍在跑 {command}：{t.Exception?.GetBaseException().Message}"),
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                var gone = !_providers.ContainsKey(providerId);
                var (code, kindText) = gone ? (4104, "provider_gone") : (4101, "timeout");
                RuntimeLog.Info("Commands", $"[bus] 失败 {callerId} → {command}（{kindText}，预算 {timeoutMs}ms）");
                return CommandResult.Fail(code, $"{kindText}: {command} ({timeoutMs}ms)");
            }

            var result = await handlerTask.ConfigureAwait(false);
            RuntimeLog.Info("Commands", $"[bus] 完成 {callerId} → {command}");
            // 横向转发语义：handler 返回 CommandResult = 它在转发一次总线调用（A 的命令内部调 B 的命令），
            // 直接透传而非包装——否则「a.poke 内部失败」在顶层会表现为 Ok=true 的嵌套结果
            return result is CommandResult inner ? inner : CommandResult.Success(result);
        }
        catch (OperationCanceledException)
        {
            var gone = !_providers.ContainsKey(providerId);
            var (code, kindText) = gone ? (4104, "provider_gone") : (4101, "timeout");
            RuntimeLog.Info("Commands", $"[bus] 失败 {callerId} → {command}（{kindText}）");
            return CommandResult.Fail(code, $"{kindText}: {command}");
        }
        catch (Exception ex)
        {
            RuntimeLog.Info("Commands", $"[bus] 失败 {callerId} → {command}（handler_error: {ex.Message}）");
            return CommandResult.Fail(-32603, $"handler_error: {ex.Message}");
        }
        finally
        {
            _hop.Value = depth;
            entry.PendingCts.TryRemove(callId, out _);
            Interlocked.Decrement(ref entry.InFlight);
        }
    }

    /// <summary>handler 执行与异常翻译（业务异常 → -32603；取消向上抛由调用方分类）。</summary>
    private static async Task<object?> InvokeHandlerAsync(CommandDeclaration declaration, JsonElement? args, CancellationToken token)
        => await declaration.Handler(args, token).ConfigureAwait(false);

    /// <summary>全名拆分：provider = 第一个点之前；短名 = 余下且不得再含点。不合法返回 (null, "")。</summary>
    private static (string?, string) SplitFullName(string command)
    {
        var idx = command.IndexOf('.');
        if (idx <= 0 || idx == command.Length - 1) return (null, "");
        var providerId = command[..idx];
        var shortName = command[(idx + 1)..];
        if (shortName.Contains('.')) return (null, "");
        return (providerId, shortName);
    }

    /// <summary>provider 侧句柄实现（锁死 providerId；Declare 失败只记审计不抛——一个坏声明不阻断其余命令）。</summary>
    private sealed class ProviderRegistry : ICommandRegistry
    {
        private readonly CommandBus _bus;
        private readonly CommandProviderKind _kind;
        private readonly Modules.ModuleTrustTier _tier;

        public string ProviderId { get; }

        public ProviderRegistry(CommandBus bus, string providerId, CommandProviderKind kind, Modules.ModuleTrustTier tier)
        {
            _bus = bus;
            ProviderId = providerId;
            _kind = kind;
            _tier = tier;
        }

        public void Declare(IEnumerable<CommandDeclaration> commands)
        {
            var entry = _bus._providers.GetOrAdd(ProviderId, _ => new ProviderEntry { Kind = _kind, Tier = _tier });
            // 整集替换：以本次声明为准，上次有而本次没有的短名摘除（在飞调用持旧 handler 快照，不受影响）
            var next = new ConcurrentDictionary<string, CommandDeclaration>(StringComparer.Ordinal);
            foreach (var cmd in commands)
            {
                if (!NamePattern.IsMatch(cmd.Name))
                {
                    RuntimeLog.Info("Commands", $"[bus] 拒绝注册 {ProviderId}.{cmd.Name}（name_invalid）");
                    continue;
                }
                if (!next.TryAdd(cmd.Name, cmd))
                {
                    RuntimeLog.Info("Commands", $"[bus] 拒绝注册 {ProviderId}.{cmd.Name}（name_invalid：同集重复）");
                    continue;
                }
            }
            entry.Kind = _kind;
            entry.Tier = _tier;
            entry.Commands.Clear();
            foreach (var kv in next) entry.Commands[kv.Key] = kv.Value;
            RuntimeLog.Info("Commands", $"[bus] 声明 provider={ProviderId}（命令 {entry.Commands.Count} 条，kind={_kind}）");
        }

        public Task<CommandResult> InvokeAsync(string command, JsonElement? args, int timeoutMs = 10_000)
            => _bus.InvokeAsync(ProviderId, command, args, timeoutMs);
    }
}
