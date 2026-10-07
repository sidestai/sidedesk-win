using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;

namespace SideDesk.Services.Commands;

/// <summary>
/// provider 侧的注册/调用句柄（ADR-0031）：由 <c>CommandBus.CreateRegistry</c> 派生，
/// <see cref="ProviderId"/> 构造时锁死。宿主加载插件/模块后把句柄交给提供方，
/// 提供方经它声明命令、并以自身身份发起横向调用。
/// </summary>
public interface ICommandRegistry
{
    /// <summary>本句柄锁死的提供方 id（命令全名前缀）。</summary>
    string ProviderId { get; }

    /// <summary>
    /// 声明/整集替换该 provider 的命令集（幂等：上次声明未包含的命令被摘除；
    /// 短名非法或冒充保留前缀由总线拒绝）。声明失败不抛出——结果记审计日志，
    /// 保证一个插件的坏声明不阻断其余插件的加载。
    /// </summary>
    void Declare(IEnumerable<CommandDeclaration> commands);

    /// <summary>
    /// 以本 provider 为调用方横向调用任意已注册命令。hop 深度（互调环）与
    /// per-provider 并发上限由总线统一记账，超限返回错误码而非抛出。
    /// </summary>
    Task<CommandBus.CommandResult> InvokeAsync(string command, JsonElement? args, int timeoutMs = 10_000);
}
