using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SideDesk.Services.Commands;

/// <summary>
/// 命令提供方来源（鉴权与审计的判据输入之一，ADR-0031）：
/// Native 进程内全权限；Html/Sidecar 各自受端侧权限门禁约束（P2 接入）。
/// </summary>
public enum CommandProviderKind
{
    /// <summary>宿主内置命令（保留前缀 <c>host.</c>，仅供宿主自身注册）。</summary>
    Host,

    /// <summary>native DLL 插件（进程内可信，ADR-0031 P1 接入）。</summary>
    Native,

    /// <summary>HTML/WebView2 插件（桥回调往返，ADR-0031 P2 接入）。</summary>
    Html,

    /// <summary>sidecar 模块（经 IModuleRuntime 下发，ADR-0031 P2 接入）。</summary>
    Sidecar,
}

/// <summary>
/// provider 侧提交的一条命令声明（ADR-0031）：<see cref="Name"/> 为**不含前缀的短名**，
/// 总线负责拼成全名 <c>provider.command</c>——句柄锁死前缀，provider 无法替他人注册
/// （ADR-0019 §4「方法名以提供方 id 起头」的沿用）。
/// </summary>
/// <param name="Name">命令短名（kebab：^[a-z][a-z0-9-]{0,63}$）。</param>
/// <param name="Description">命令用途（目录展示与审计用，一句话）。</param>
/// <param name="Handler">命令实现。必须尊重 CancellationToken（provider 注销/调用超时靠它尽快退出）。</param>
/// <param name="ParamsSchema">参数 schema（JSON Schema 子集：type/properties/required；可空）。</param>
public sealed record CommandDeclaration(
    string Name,
    string Description,
    Func<JsonElement?, CancellationToken, Task<object?>> Handler,
    JsonElement? ParamsSchema = null);

/// <summary>
/// 命令目录项（list/describe 的只读形状；handler 不经此类型外泄）。
/// </summary>
public sealed record CommandDescriptor(
    string Name,
    string ProviderId,
    CommandProviderKind ProviderKind,
    Modules.ModuleTrustTier Tier,
    string Description,
    JsonElement? ParamsSchema)
{
    /// <summary>全名 provider.command。</summary>
    public string FullName => $"{ProviderId}.{Name}";
}
