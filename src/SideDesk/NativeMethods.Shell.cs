// ============================================================================
// NativeMethods.Shell.cs — explorer shell 可观测性相关 Win32 常量（自 NativeMethods.cs 拆出）
// 迁出原因：ADR-0011 巨类「只减不增」；#185 的 ExplorerShellWatcher 探测 shell 挂起需 WM_NULL，
//          直接加进主文件会顶破冻结基线，故拆入本 partial（#274 步骤 2）。
// ============================================================================
namespace SideDesk;

internal static partial class NativeMethods
{
    // 空消息：仅探测目标窗口消息泵是否存活（explorer 挂起观测用）
    internal const uint WM_NULL = 0x0000;
}
