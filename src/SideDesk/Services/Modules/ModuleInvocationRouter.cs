using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using SideDesk.Models;

namespace SideDesk.Services.Modules;

/// <summary>
/// 模块外部调用桥（#742）：把**外部词法** <c>module::&lt;moduleId&gt;::&lt;method&gt;</c> 归一化为
/// 模块方法调用，并在调用前做一次只读三态检查。
///
/// <para><b>为什么不直接暴露 <c>provider.command</c></b>：外部调用方（按钮、脚本、将来的自定义
/// scheme）不该认识命令总线的点号分段，而总线也不该认识 <c>::</c> 分隔——两种词法各有一侧不认识，
/// 故映射只留这一处（第二份实现必然漂移，ADR-0019 §5 的同一个态度）。</para>
///
/// <para><b>派发复用既有链路</b>：归一化后不必新开一条模块专线——<see cref="ModuleUiRuntime"/>
/// 已封装「拉起边车 → 拿终态回复」，本类只在它之前补三态检查。命令总线那条路（<c>command.invoke</c>）
/// 要求模块先 <c>commands.declare</c>，是模块作者的额外声明；本桥面向「调用模块自己的方法」，
/// 与卡片动作走同一条路，判据不分叉。</para>
///
/// <para><b>三态是四态</b>（#742 更正）：<c>not_installed</c>（清单不在）/ <c>artifact_missing</c>
/// （清单在、入口产物没了）/ <c>spawn_failed</c>（进程起不来或握手失败）/ <c>module_error</c>
/// （模块自己回了业务错误，原地透传码与文案）。**「未授权」不是这四个之一**——ADR-0019 授权的是
/// 「模块能用哪些宿主能力族」，不是「模块能不能被调」；未授权要等被调方法真去要能力时由
/// <see cref="ModuleApiBus"/> 回 2002，不能在这里冒充成「未安装」（#184 那类误报的正解）。</para>
/// </summary>
public sealed class ModuleInvocationRouter
{
    /// <summary>外部词法的前缀（<c>module::</c>）。</summary>
    public const string Scheme = "module::";

    /// <summary>调用前检查的终态（与 <see cref="ModuleInvocationResult"/> 的码一一对应）。</summary>
    public enum InvocationState
    {
        /// <summary>清单不在模块目录里（未装）。</summary>
        NotInstalled,
        /// <summary>清单在，但清单 <c>entry</c> 指向的产物不存在（装了但坏）。</summary>
        ArtifactMissing,
        /// <summary>进程起不来 / 握手超时 / 半路死亡（边界失败）。</summary>
        SpawnFailed,
        /// <summary>模块被调用了，但它回了业务错误（码原样透传）。</summary>
        ModuleError,
        /// <summary>模块正常回了结果。</summary>
        Ok,
    }

    /// <summary>
    /// 一次外部调用的结果。**四种失败互不冒充**：调用点据此决定引导到哪（未装 → 插件页第三方模块区、
    /// 产物缺失 → 提示重装、业务错误 → 原样展示模块的话）。
    /// </summary>
    public sealed record ModuleInvocationResult(
        InvocationState State,
        string ModuleId,
        string Method,
        JsonElement? Result = null,
        int ErrorCode = 0,
        string ErrorMessage = "")
    {
        public bool Ok => State == InvocationState.Ok;

        /// <summary>面向调用点的一句话（i18n 键已解析；失败时带模块 id 与原因）。</summary>
        public string Message => State switch
        {
            InvocationState.Ok => Framework.Lang.T("moduleInvoke.ok"),
            InvocationState.NotInstalled => Framework.Lang.TF("moduleInvoke.notInstalled", ModuleId),
            InvocationState.ArtifactMissing => Framework.Lang.TF("moduleInvoke.artifactMissing", ModuleId),
            InvocationState.SpawnFailed => Framework.Lang.TF("moduleInvoke.spawnFailed", ModuleId, ErrorMessage),
            InvocationState.ModuleError => Framework.Lang.TF("moduleInvoke.moduleError", ModuleId, ErrorCode, ErrorMessage),
            _ => Framework.Lang.T("moduleInvoke.failed"),
        };
    }

    /// <summary>调用前的只读检查结果（测试接缝与生产共用同一份判据）。</summary>
    public enum Precheck
    {
        /// <summary>可以调用。</summary>
        Ready,
        /// <summary>未装。</summary>
        NotInstalled,
        /// <summary>装了但产物缺失。</summary>
        ArtifactMissing,
    }

    /// <summary>
    /// 未装时的引导出口（宿主 UI 接线注入；测试可换替身）。
    /// 参数 = 模块 id（调用点可据此预选第三方模块区）。
    /// </summary>
    public Action<string>? ShowInstallGuide { get; set; }

    /// <summary>产物缺失 / 起不来时的提示出口（宿主 UI 接线注入）。参数 = (消息, 标题)。</summary>
    public Action<string, string?>? ShowNotice { get; set; }

    /// <summary>
    /// 进程级引导出口（组合根装配一次，见 <c>AppBootstrap.WireUiCallbacks</c>）。
    ///
    /// <para><b>为什么是静态的</b>：入口不止一处（宿主按钮、命令总线 <c>host.module-invoke</c>、
    /// 将来的自定义 scheme），它们各自 <c>new</c> 一个 router 的话，每个都要重复接线一次 UI 回调——
    /// 漏接的那一处会静默不引导。静态出口让「引导去哪」只有一个落点（#742 的纪律：
    /// 引导判据不写第二份）。实例属性优先，回落静态。</para>
    /// </summary>
    public static Action<string>? ShowInstallGuideGlobal { get; set; }

    /// <summary>进程级提示出口（同上，静态兜底）。</summary>
    public static Action<string, string?>? ShowNoticeGlobal { get; set; }

    /// <summary>触发未装引导（实例属性优先，回落进程级）。</summary>
    private void GuideInstall(string moduleId)
        => (ShowInstallGuide ?? ShowInstallGuideGlobal)?.Invoke(moduleId);

    /// <summary>触发提示（实例属性优先，回落进程级）。</summary>
    private void Notice(string message, string? title = null)
        => (ShowNotice ?? ShowNoticeGlobal)?.Invoke(message, title);

    /// <summary>
    /// 解析外部词法。合法：<c>module::&lt;id&gt;::&lt;method&gt;</c>；
    /// 非法返回 false 并给出原因（不抛——调用点给用户看的是提示，不是异常栈）。
    ///
    /// <para>id 与 method 都按**非空且无分隔符**判：多余段落（<c>module::a::b::c</c>）、
    /// 空段（<c>module::::open</c>）、缺前缀（<c>vcode::open</c>）一律拒——
    /// 「宽容解析」在这里的代价是调用到错的模块，比报错贵得多。</para>
    /// </summary>
    public static bool TryParse(string? invocation, out string moduleId, out string method, out string error)
    {
        moduleId = "";
        method = "";
        error = "";
        if (string.IsNullOrWhiteSpace(invocation))
        {
            error = Framework.Lang.T("moduleInvoke.empty");
            return false;
        }

        var text = invocation.Trim();
        if (!text.StartsWith(Scheme, StringComparison.Ordinal))
        {
            error = Framework.Lang.TF("moduleInvoke.badScheme", Scheme);
            return false;
        }

        var rest = text[Scheme.Length..];
        var parts = rest.Split("::", StringSplitOptions.None);
        if (parts.Length != 2)
        {
            error = Framework.Lang.TF("moduleInvoke.badSyntax", Scheme);
            return false;
        }

        moduleId = parts[0].Trim();
        method = parts[1].Trim();
        if (moduleId.Length == 0 || method.Length == 0)
        {
            error = Framework.Lang.TF("moduleInvoke.badSyntax", Scheme);
            return false;
        }

        // 形态判据与清单 id / 命令短名同源（kebab，ADR-0019 §4）：不合格的 id 根本不可能被装上，
        // 提前拒可以挡住「用路径穿越词法去摸目录」这类输入（SanitizeDirName 还会再兜一层）。
        if (!IsKebab(moduleId) || !IsKebab(method))
        {
            error = Framework.Lang.TF("moduleInvoke.badName", moduleId.Length > 0 ? moduleId : method);
            return false;
        }
        return true;
    }

    /// <summary>kebab 形态（与命令总线 / 能力注册表同一份判据）。</summary>
    private static bool IsKebab(string s)
        => s.Length is > 0 and <= 64 && s.All(c => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-')
           && s[0] >= 'a' && s[0] <= 'z';

    /// <summary>
    /// 调用前的只读检查（**不启动任何进程**）：未装 / 产物缺失 / 就绪。
    /// 判据全部取自既有实现（<see cref="ModuleCatalog.Find"/> + 清单 <c>entry</c>），不写第二份。
    /// </summary>
    public Precheck Check(ModuleManifest? manifest)
    {
        if (manifest == null) return Precheck.NotInstalled;
        if (string.IsNullOrWhiteSpace(manifest.Entry)) return Precheck.ArtifactMissing;
        var entry = Path.Combine(manifest.SourceDirectory ?? "", manifest.Entry);
        return File.Exists(entry) ? Precheck.Ready : Precheck.ArtifactMissing;
    }

    /// <summary>
    /// 按外部词法发起一次调用（含三态检查与引导）。**不抛**——失败以
    /// <see cref="ModuleInvocationResult"/> 的终态返回（与命令总线「错误走返回值」同口径）。
    /// </summary>
    /// <param name="invocation">外部词法，如 <c>module::vcode::open</c>。</param>
    /// <param name="value">带值动作的值（无值传 null）——形状经 <see cref="ModuleUiRuntime"/> 统一。</param>
    /// <param name="guideOnNotInstalled">未装时是否触发 <see cref="ShowInstallGuide"/>（外部入口传 true；
    /// 程序化候选探测传 false，免得探测本身弹出安装引导）。</param>
    public async Task<ModuleInvocationResult> InvokeAsync(string invocation, string? value = null,
        bool guideOnNotInstalled = true)
    {
        if (!TryParse(invocation, out var moduleId, out var method, out var error))
        {
            Framework.RuntimeLog.Info("Modules", $"[module-invoke] 拒绝调用（词法非法）：{invocation} —— {error}");
            Notice(error);
            return new ModuleInvocationResult(InvocationState.NotInstalled, "", "", ErrorMessage: error);
        }

        var manifest = ModuleCatalog.Find(moduleId);
        switch (Check(manifest))
        {
            case Precheck.NotInstalled:
                Framework.RuntimeLog.Info("Modules", $"[module-invoke] {moduleId}::{method} → not_installed");
                if (guideOnNotInstalled) GuideInstall(moduleId);
                return new ModuleInvocationResult(InvocationState.NotInstalled, moduleId, method);

            case Precheck.ArtifactMissing:
                Framework.RuntimeLog.Warn("Modules",
                    $"[module-invoke] {moduleId}::{method} → artifact_missing（清单在，entry 产物不在）");
                Notice(new ModuleInvocationResult(
                    InvocationState.ArtifactMissing, moduleId, method).Message);
                return new ModuleInvocationResult(InvocationState.ArtifactMissing, moduleId, method);
        }

        // 起运行时（若未起）并调用：边界失败与业务失败在 ModuleUiRuntime 处已分流。
        // 外部调用是**一次性**语义（命令总线 host.module-invoke / 按钮点击），不复用卡片级
        // 运行器（卡片级是 ByCard 键控的共享池语义）；这里按调用建一个临时运行器，
        // 完成后 Dispose 归还池（ModuleRuntimePool 配额不泄漏，ADR-0027）。
        using var runtime = new ModuleUiRuntime(manifest!);
        try
        {
            await runtime.EnsureStartedAsync().ConfigureAwait(false);
        }
        catch (ModuleSidecarException ex)
        {
            Framework.RuntimeLog.Warn("Modules",
                $"[module-invoke] {moduleId}::{method} → spawn_failed（{ex.Kind}）：{ex.Message}");
            var failed = new ModuleInvocationResult(InvocationState.SpawnFailed, moduleId, method,
                ErrorMessage: ex.Kind.ToString());
            Notice(failed.Message);
            return failed;
        }
        catch (ModuleRuntimeQuotaException ex)
        {
            Framework.RuntimeLog.Warn("Modules", $"[module-invoke] {moduleId}::{method} → spawn_failed（配额）：{ex.Message}");
            var failed = new ModuleInvocationResult(InvocationState.SpawnFailed, moduleId, method,
                ErrorMessage: ex.Message);
            Notice(failed.Message);
            return failed;
        }

        var reply = await runtime.InvokeWithResultAsync(method, value).ConfigureAwait(false);
        if (reply == null)
        {
            // 运行器只把边界失败记了日志、不抛（它面向 UI 卡片的容错口径）；本桥要一个明确终态
            var failed = new ModuleInvocationResult(InvocationState.SpawnFailed, moduleId, method,
                ErrorMessage: "no_reply");
            Notice(failed.Message);
            return failed;
        }

        if (reply.IsError)
        {
            Framework.RuntimeLog.Info("Modules",
                $"[module-invoke] {moduleId}::{method} → module_error {reply.ErrorCode}: {reply.ErrorMessage}");
            return new ModuleInvocationResult(InvocationState.ModuleError, moduleId, method,
                reply.Result, reply.ErrorCode, reply.ErrorMessage);
        }

        Framework.RuntimeLog.Info("Modules", $"[module-invoke] {moduleId}::{method} → ok");
        return new ModuleInvocationResult(InvocationState.Ok, moduleId, method, reply.Result);
    }

    /// <summary>
    /// 只做三态检查、不触发引导（程序化候选探测用：调用点先问「这个模块能不能被调」，
    /// 再决定是否让用户看见——探测本身不该弹窗）。
    /// </summary>
    public (InvocationState State, string ModuleId, string Method, string Error) ParseAndCheck(string? invocation)
    {
        if (!TryParse(invocation, out var moduleId, out var method, out var error))
            return (InvocationState.NotInstalled, "", "", error);
        return Check(ModuleCatalog.Find(moduleId)) switch
        {
            Precheck.NotInstalled => (InvocationState.NotInstalled, moduleId, method, ""),
            Precheck.ArtifactMissing => (InvocationState.ArtifactMissing, moduleId, method, ""),
            _ => (InvocationState.Ok, moduleId, method, ""),
        };
    }

    /// <summary>
    /// 已装且产物齐备、可用于「外部入口候选」的模块清单（按 id 序）。
    /// 供宿主按钮/设置页列出可调目标，避免每处各自调 <see cref="ModuleCatalog"/>。
    /// </summary>
    public static IReadOnlyList<ModuleManifest> ListInvocable()
    {
        var all = new ModuleCatalog().Scan();
        return all.Where(m => !string.IsNullOrWhiteSpace(m.Entry)
                              && File.Exists(Path.Combine(m.SourceDirectory ?? "", m.Entry)))
            .OrderBy(m => m.Id, StringComparer.Ordinal)
            .ToList();
    }
}
