using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using SideDesk.Models;
using SideDesk.Services.Modules;

namespace SideDesk.Windows;

/// <summary>
/// 模块窗口的**单实例宿主**与 `ui.*` 帧的 UI 侧实现（#774，协议见 docs/module-window-protocol.md）。
///
/// <para>职责三件：</para>
/// <list type="number">
/// <item>**挂载面解析**：把模块请求的 `surface`（可能缺省）归一成确定的一种，非法即按协议给错误码；</item>
/// <item>**单实例**：同一挂载面同时至多一个窗口——命中即恢复+聚焦，重复 `ui.open` 只会得到 `focused`；</item>
/// <item>**生命周期帧**：`opened`/`focused`/`closed` 的发送点（时序错了模块就收不到）。</item>
/// </list>
///
/// <para><b>为什么在 UI 层</b>：它要构造 WPF 窗口。服务层经 <see cref="ModuleSurfaceBridge"/> 调用，
/// 由组合根装配期注入（`AppBootstrap.WireUiCallbacks`）——服务层不得反向引用 `Windows/`
/// （领域依赖方向门禁）。</para>
///
/// <para><b>线程</b>：`ui.open` 帧在帧泵线程到达，本类统一切到 UI 线程处理（`Application.Current.Dispatcher`）；
/// 无 Application（非 WPF 宿主/旧测试）时明确回 4203 而不是假装成功。</para>
/// </summary>
public static class ModuleSurfaceHost
{
    // 错误码的唯一定义在服务层（ModuleSurfaceBridge.*）——本类只消费，不另立一份。
    private const int NoUiSurface = ModuleSurfaceBridge.NoUiSurface;
    private const int SurfaceNotDeclared = ModuleSurfaceBridge.SurfaceNotDeclared;
    private const int WindowCreateFailed = ModuleSurfaceBridge.WindowCreateFailed;

    /// <summary>存活窗口注册表：键 = surfaceKey（`tool:&lt;id&gt;` / `overlay:&lt;id&gt;`），与 <see cref="ModuleUiRuntime.ForSurface"/> 同口径。</summary>
    private static readonly Dictionary<string, Window> Live = new(StringComparer.Ordinal);

    private static readonly object Gate = new();

    /// <summary>
    /// 装配接缝（组合根调一次）：把 `ui.open`/`ui.close` 的处理权挂到 <see cref="ModuleSurfaceBridge.Handler"/>。
    /// </summary>
    public static void Register()
    {
        ModuleSurfaceBridge.Handler = HandleAsync;
    }

    /// <summary>
    /// 给 UI 入口（设置-工具页）用的**同一套**单实例开窗：命中即聚焦，未命中才新建。
    /// 抽出来是为了让「手点」与「`ui.open`」走同一条路——两条路各写一遍必然漂移（一个能做到单实例、另一个做不到）。
    /// </summary>
    /// <param name="owner">宿主窗口（`CenterOwner` 与任务栏归属用；null = 无主窗口，居中屏幕）。</param>
    /// <returns>命中的挂载面 token（`"tool"` / `"overlay"`）；模块未声明 UI 形态时返回 null 且不开窗。</returns>
    public static string? OpenFromUi(ModuleManifest manifest, string token, Window? owner = null)
    {
        var reply = OpenCore(manifest, token, null, owner);
        return reply.Ok ? token : null;
    }

    /// <summary>给 UI 入口用的单实例开窗（按 mounts 取缺省面）。</summary>
    public static string? OpenFromUi(ModuleManifest manifest, Window? owner = null)
    {
        var (token, _) = ResolveSurface(manifest, null);
        if (token == null) return null;
        return OpenFromUi(manifest, token, owner);
    }

    private static async Task<ModuleSurfaceReply> HandleAsync(ModuleSurfaceRequest req)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null)
            return ModuleSurfaceReply.Fail(WindowCreateFailed, "宿主没有 UI 线程（Application.Current 为空）");
        if (dispatcher.CheckAccess()) return HandleCore(req);
        // 帧泵线程 → UI 线程。不阻塞等待：本方法本身是 async，await 即可（阻塞会是"帧泵等 UI、
        // UI 又在等帧泵"的死锁面）。
        return await dispatcher.InvokeAsync(() => HandleCore(req)).Task.ConfigureAwait(false);
    }

    private static ModuleSurfaceReply HandleCore(ModuleSurfaceRequest req)
    {
        var manifest = ModuleCatalog.Find(req.ModuleId);
        if (manifest == null)
            return ModuleSurfaceReply.Fail(SurfaceNotDeclared, $"模块 {req.ModuleId} 不在已装清单里");

        if (string.Equals(req.Method, "ui.close", StringComparison.Ordinal))
            return CloseCore(manifest, req.Surface);

        return OpenCore(manifest, req.Surface, req.Activation);
    }

    // ------------------------------------------------------------------
    // 挂载面解析（纯函数，单测直接驱动）
    // ------------------------------------------------------------------

    /// <summary>
    /// 解析模块请求的挂载面（纯函数）：返回 `("tool"/"overlay", 0)`，或 `(null, 错误码)`。
    ///
    /// <para>规则（协议 §三）：请求给了 `surface` 就必须在 `mounts` 里；没给则取 `mounts` 里第一个
    /// tool/overlay（数组顺序即优先级）；两者都没有 = 4201。</para>
    ///
    /// <para><b>与协议文档的一处刻意偏离</b>：文档 §三 的缺省规则末尾写着「只声明 card 则回 tool」，
    /// 而 §三 的错误表又写「纯 card 模块请求开窗 = 4201」。两者冲突，此处按**错误表**实现——
    /// 对只声明 card 的模块回 `"tool"` 会造出一个它没声明过的窗口，比明确拒绝更糟。</para>
    /// </summary>
    /// <returns>成功给 token 与 0；失败给 null 与错误码。</returns>
    public static (string? Token, int ErrorCode) ResolveSurface(ModuleManifest manifest, string? requested)
    {
        bool hasTool = manifest.HasMount(ModuleMountKind.Tool);
        bool hasOverlay = manifest.HasMount(ModuleMountKind.Overlay);

        if (!hasTool && !hasOverlay) return (null, NoUiSurface);

        if (!string.IsNullOrEmpty(requested))
        {
            if (string.Equals(requested, ModuleMounts.Tool, StringComparison.Ordinal))
                return hasTool ? (ModuleMounts.Tool, 0) : (null, SurfaceNotDeclared);
            if (string.Equals(requested, ModuleMounts.Overlay, StringComparison.Ordinal))
                return hasOverlay ? (ModuleMounts.Overlay, 0) : (null, SurfaceNotDeclared);
            // 认不出或不该开窗的形态（card / background / 乱写）
            return (null, SurfaceNotDeclared);
        }

        // 缺省：mounts 数组顺序即优先级，取第一个可承载窗口的形态
        foreach (var raw in manifest.Mounts)
        {
            if (string.Equals(raw, ModuleMounts.Tool, StringComparison.Ordinal) && hasTool) return (ModuleMounts.Tool, 0);
            if (string.Equals(raw, ModuleMounts.Overlay, StringComparison.Ordinal) && hasOverlay) return (ModuleMounts.Overlay, 0);
        }
        return hasTool ? (ModuleMounts.Tool, 0) : (ModuleMounts.Overlay, 0);
    }

    // ------------------------------------------------------------------
    // 开 / 关
    // ------------------------------------------------------------------

    private static ModuleSurfaceReply OpenCore(ModuleManifest manifest, string? requested, JsonElement? activation, Window? owner = null)
    {
        var (token, code) = ResolveSurface(manifest, requested);
        if (token == null) return ModuleSurfaceReply.Fail(code, DescribeResolveFailure(code, manifest, requested));

        var key = token + ModuleUiRuntime.SurfaceKeySeparator + manifest.Id;
        var live = FindLive(key);
        if (live != null)
        {
            if (live.WindowState == WindowState.Minimized) live.WindowState = WindowState.Normal;
            live.Activate();
            (live as ModuleSurfaceWindow)?.EmitLifecycle("focused", activation);
            return ModuleSurfaceReply.Success(new { focused = true, surface = token });
        }

        try
        {
            Window created = string.Equals(token, ModuleMounts.Overlay, StringComparison.Ordinal)
                ? new ModuleOverlayWindow(manifest)
                : new ModuleToolWindow(manifest);
            if (owner != null && !ReferenceEquals(owner, created)) created.Owner = owner;
            lock (Gate) { Live[key] = created; }
            created.Closed += (_, _) => { lock (Gate) { Live.Remove(key); } };
            created.Show();
            // opened 在 Show 之后**立即**发：reply 紧接着返回，模块必须先看到 opened 再看 result
            // （等到 ContentRendered 才能发的话，reply 会先到，模块无从判断窗口是否真的建起来了）。
            (created as ModuleSurfaceWindow)?.EmitLifecycle("opened", activation);
            return ModuleSurfaceReply.Success(new { focused = false, surface = token });
        }
        catch (Exception ex)
        {
            lock (Gate) { Live.Remove(key); }
            Framework.RuntimeLog.Warn("Modules", $"[moduleUi] {manifest.Id} 窗口创建失败：{ex.Message}");
            return ModuleSurfaceReply.Fail(WindowCreateFailed, $"窗口创建失败：{ex.Message}");
        }
    }

    private static ModuleSurfaceReply CloseCore(ModuleManifest manifest, string? requested)
    {
        // 缺省面：只存在一个存活窗口时关它（否则模块开的是 overlay、缺省解析成 tool，会关不掉自己的窗）；
        // 两个都在或都不在时按协议缺省规则走（幂等：关不存在的窗口回 closed:false，不算错）。
        string? token;
        if (string.IsNullOrEmpty(requested))
        {
            var alive = LiveSurfaces(manifest.Id);
            if (alive.Count == 1) token = alive[0];
            else
            {
                var (resolved, code) = ResolveSurface(manifest, null);
                if (resolved == null) return ModuleSurfaceReply.Fail(code, DescribeResolveFailure(code, manifest, null));
                token = resolved;
            }
        }
        else
        {
            var (resolved, code) = ResolveSurface(manifest, requested);
            if (resolved == null) return ModuleSurfaceReply.Fail(code, DescribeResolveFailure(code, manifest, requested));
            token = resolved;
        }

        var win = FindLive(token + ModuleUiRuntime.SurfaceKeySeparator + manifest.Id);
        if (win == null) return ModuleSurfaceReply.Success(new { closed = false, surface = token });
        win.Close();   // 正常关窗流程：closed 帧与运行时撤退都在窗口的 Closed 处理器里
        return ModuleSurfaceReply.Success(new { closed = true, surface = token });
    }

    // ------------------------------------------------------------------
    // 注册表读取
    // ------------------------------------------------------------------

    private static Window? FindLive(string key)
    {
        Window? w;
        lock (Gate)
        {
            if (!Live.TryGetValue(key, out w)) return null;
            if (w != null) return w;
            Live.Remove(key);
            return null;
        }
    }

    private static List<string> LiveSurfaces(string moduleId)
    {
        var hits = new List<string>();
        lock (Gate)
        {
            foreach (var kv in Live)
            {
                if (kv.Value == null) continue;
                var expected = ModuleUiRuntime.SurfaceKeySeparator + moduleId;
                if (!kv.Key.EndsWith(expected, StringComparison.Ordinal)) continue;
                hits.Add(kv.Key.Substring(0, kv.Key.Length - expected.Length));
            }
        }
        return hits;
    }

    private static string DescribeResolveFailure(int code, ModuleManifest manifest, string? requested)
    {
        if (code == NoUiSurface)
            return $"模块 {manifest.Id} 的 mounts 不含 tool/overlay（当前 [{string.Join(",", manifest.Mounts)}]）—— 窗口形态要在 module.json 声明后才能请求开窗";
        return $"模块 {manifest.Id} 未声明挂载形态 '{requested ?? "(缺省)"}'（当前 [{string.Join(",", manifest.Mounts)}]）";
    }
}
