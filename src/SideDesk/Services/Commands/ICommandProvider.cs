namespace SideDesk.Services.Commands;

/// <summary>
/// native 插件的**可选**命令注册入口（ADR-0031 P1）：插件在实现 <c>ISideDeskPlugin</c> 之外
/// 再实现本接口，宿主在 <c>OnLoaded</c> 之后调用 <see cref="RegisterCommands"/>——
/// 传入的句柄已锁死 providerId（命令全名前缀由总线拼，插件无法替他人注册）。
///
/// <para>句柄可在运行期保留：动态增删命令 = 再次 <c>Declare</c>（幂等整集替换）。
/// 插件卸载无需逐条撤销——宿主侧 <c>CommandBus.RemoveProvider</c> 批量摘除，
/// 在飞调用以 <c>provider_gone</c>（4104）终态完成。</para>
///
/// <para>不并入 <c>ISideDeskPlugin</c>：保持既有插件契约零破坏，未实现者行为不变。</para>
/// </summary>
public interface ICommandProvider
{
    /// <summary>向总线声明本插件提供的命令集（宿主加载后调用一次；句柄可留存后续整集替换）。</summary>
    void RegisterCommands(ICommandRegistry registry);
}
