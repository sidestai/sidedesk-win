using System;

namespace SideDesk.Services.Voice;

/// <summary>
/// 目标窗口守卫（ADR-0014）：判断"此刻能不能安全地往目标窗口打字"。
/// 会话开始瞬间抓一次窗口句柄，之后每次注入前复核。
/// </summary>
internal static class VoiceTargetWindow
{
    /// <summary>
    /// 抓取注入目标。**必须在任何 SideDesk 窗口显示之前调用**——
    /// 一旦浮动窗/气泡先弹出来，前台窗口就变成我们自己了，会自己给自己打字。
    /// </summary>
    public static IntPtr Capture() => NativeMethods.GetForegroundWindow();

    /// <summary>
    /// 目标仍在前台、且没有输入法组合态时才允许注入。
    /// 返回 false 时调用方应**挂起**而不是降级：用户可能只是临时切了下窗口，切回来还能继续。
    /// </summary>
    public static bool IsSafeToInject(IntPtr target)
    {
        if (target == IntPtr.Zero) return false;
        if (NativeMethods.GetForegroundWindow() != target) return false;
        if (NativeMethods.HasImeComposition(target)) return false;
        return true;
    }
}

/// <summary>
/// 模式 a 注入会话（ADR-0014）：把流式快照"边说边打"进目标应用的输入框，像微信一样。
///
/// <para><b>只用一个字符串账本</b>：<see cref="InjectedText"/> 记录我们已经打进去的内容。
/// 每次快照到达就按 <see cref="TextEditPlanner"/> 算出"退几格 + 重打什么"，账本随之更新。
/// 因为退格只影响我们刚打的这段，所以不需要知道目标应用里光标的绝对位置。</para>
///
/// <para><b>三种结局</b>：正常完成（<see cref="Complete"/> 返回 true）／降级（<see cref="IsActive"/>
/// 转 false，调用方改为松手粘贴**剩余部分**）／挂起（不改变状态，等下一帧再试）。
/// 降级是**单向**的：一旦降级就不再尝试注入，避免"打一半、粘一半"的错乱。</para>
///
/// <para>非线程安全：全部调用须在 UI 线程（快照已经 <c>Dispatcher.Invoke</c> 切过来）。</para>
/// </summary>
public sealed class VoiceInjectionSession
{
    private readonly IntPtr _target;
    private readonly int _maxRetract;
    private readonly Func<string, bool>? _looksLikeTask;

    private bool _firstApplyDone;

    /// <param name="targetWindow">注入目标（会话开始前抓的前台窗口）</param>
    /// <param name="maxRetract">单次回改允许的最大退格数，超出即降级</param>
    /// <param name="looksLikeTask">任务前缀判定（如 AgentGatewayClient.LooksLikeTask）。
    /// 必须在**第一次注入之前**判掉——否则任务文本会先被打进目标应用、再被路由一次。</param>
    public VoiceInjectionSession(IntPtr targetWindow, int maxRetract = 12, Func<string, bool>? looksLikeTask = null)
    {
        _target = targetWindow;
        _maxRetract = Math.Max(0, maxRetract);
        _looksLikeTask = looksLikeTask;
    }

    /// <summary>会话是否仍在注入（false = 已降级，调用方改为粘贴）</summary>
    public bool IsActive { get; private set; } = true;

    /// <summary>降级原因（日志与提示用）</summary>
    public string? FallbackReason { get; private set; }

    /// <summary>已成功注入的文本（降级时调用方据此只粘剩余部分）</summary>
    public string InjectedText { get; private set; } = "";

    /// <summary>应用一帧快照。挂起时不改变状态；降级后直接返回。</summary>
    public void Apply(VoiceTranscript t)
    {
        ApplyText(t.Text);
    }

    /// <summary>
    /// 收尾：把最终文本补齐注入。返回 true 表示**模式 a 处理完毕**（调用方不要再粘贴）；
    /// false 表示需由调用方粘贴（已降级，或用例外的目标窗口）。
    /// </summary>
    public bool Complete(string finalText)
    {
        if (!IsActive) return false;
        ApplyText(finalText ?? "");
        return IsActive;
    }

    /// <summary>放弃会话（例如文本被判定为任务、要路由给 Agent）：不再补粘。</summary>
    public void Abort()
    {
        IsActive = false;
        FallbackReason ??= "aborted";
    }

    private void ApplyText(string text)
    {
        if (!IsActive) return;
        text ??= "";

        // 任务前缀必须在第一次落字之前判掉，且此判定与降级不同：它要**放弃注入**而不是回退粘贴
        if (!_firstApplyDone)
        {
            _firstApplyDone = true;
            if (_looksLikeTask != null && _looksLikeTask(text))
            {
                Abort();
                return;
            }
        }

        if (text == InjectedText) return;

        // 目标不在前台或有 IME 组合态：挂起（不动账本），下一帧再试
        if (!VoiceTargetWindow.IsSafeToInject(_target)) return;

        var plan = TextEditPlanner.Compute(InjectedText, text, _maxRetract);
        if (plan.TooLarge)
        {
            Fallback("回改超限");
            return;
        }

        if (plan.Backspaces > 0 && !NativeMethods.SendBackspaces(plan.Backspaces))
        {
            Fallback("退格被系统拒绝（目标窗口可能以管理员权限运行）");
            return;
        }
        if (plan.ToType.Length > 0 && !NativeMethods.SendUnicodeText(plan.ToType))
        {
            Fallback("字符输入被系统拒绝");
            return;
        }

        InjectedText = text;
    }

    private void Fallback(string reason)
    {
        IsActive = false;
        FallbackReason = reason;
        Framework.RuntimeLog.Warn("Voice", $"注入降级为松手粘贴：{reason}（已注入 {InjectedText.Length} 字）");
    }
}
