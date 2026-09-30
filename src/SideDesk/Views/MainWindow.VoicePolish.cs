using System;
using System.Threading.Tasks;
using System.Windows;
using SideDesk.Services.Voice;

namespace SideDesk
{
    /// <summary>
    /// 浮动窗「整理文字」接线（ADR-0014，对标微信 PC 语音输入的「整理文字」）。
    ///
    /// <para><b>两层整理，规则层永远是兜底</b>：先跑 <see cref="SpeechTextPolisher"/>（本地、瞬时、无网），
    /// 再把结果交给 <see cref="VoicePolishLlmClient"/> 由已配置的对话模型润色；LLM 未配置或失败即静默用规则层结果。
    /// 顺序不能反——把 ASR 原文直接喂给模型，模型更容易顺手改写；先进规则层能让模型只做"顺句"这件事。</para>
    ///
    /// <para><b>整理结果只回填到浮动窗 + 剪贴板，不向目标应用重新打字</b>：会话结束后我们已无法确知
    /// 那段文字落到了哪里（粘贴模式下更是如此）、用户是否又在目标应用里改过。此时再向任意前台窗口
    /// 退格重打，就是"它改我说话"，代价远大于收益。要拿整理结果，用户从剪贴板或面板取即可。
    /// 这是与微信的一处**有意差距**，记在 docs/voice-wechat-gap.md。</para>
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>防重入：整理进行中忽略再次点击（LLM 那段有网络往返，几百毫秒到数秒）</summary>
        private bool _voicePolishing;

        /// <summary>点击「整理文字」：整理当前浮动窗内容并回填。</summary>
        private async void FloatingContext_PolishRequested(string content)
        {
            if (_voicePolishing) return;
            if (string.IsNullOrWhiteSpace(content)) return;
            // 整理仅由浮窗内的「整理文字」按钮触发，此时浮窗必然已创建；仍做一道空守卫
            var fc = _fcWindow;
            if (fc == null) return;

            _voicePolishing = true;
            fc.SetPolishBusy(true);
            try
            {
                // 规则层：本地瞬时，先跑。它也是 LLM 不可用时的最终结果。
                var rules = SpeechTextPolisher.Polish(content, SpeechPolishOptions.FromTuning());

                var final = rules.Text;
                if (VoicePolishLlmClient.IsConfigured())
                {
                    var llm = await new VoicePolishLlmClient().PolishAsync(rules.Text).ConfigureAwait(true);
                    if (!string.IsNullOrWhiteSpace(llm)) final = llm;
                }

                // 面板内容在 await 期间可能已被剪贴板/输入框事件改写：只有内容没变才回填，
                // 否则会把整理结果盖到一段不相干的文本上
                if (!string.Equals(fc.CurrentContent, content, StringComparison.Ordinal)) return;

                if (string.Equals(final, content, StringComparison.Ordinal))
                {
                    Framework.RuntimeLog.Info("Voice", "整理文字：无可整理内容，文本未变");
                    return;
                }

                fc.SetContent(final);
                TrySetClipboard(final);
                Framework.RuntimeLog.Info("Voice",
                    $"整理文字完成：{content.Length} 字 → {final.Length} 字（规则层删 {rules.RemovedCount} 字，LLM={(final == rules.Text ? "未启用" : "已润色")}）");

                // 面板内容已变更，来源不再是"刚识别出的语音原文"——收起整理按钮避免二次整理
                fc.SetPolishAvailable(false);
            }
            catch (Exception ex)
            {
                // async void 里异常不得逃逸（会打崩进程）
                Framework.RuntimeLog.Warn("Voice", $"整理文字失败，保留原文：{ex.Message}");
            }
            finally
            {
                _voicePolishing = false;
                fc.SetPolishBusy(false);
            }
        }

        /// <summary>把整理结果放进剪贴板（用户在目标应用里一次粘贴即可换上整理后的文本）。</summary>
        private static void TrySetClipboard(string text)
        {
            try { Clipboard.SetText(text); }
            catch (Exception ex) { Framework.RuntimeLog.Debug("Voice", $"整理文字写剪贴板失败: {ex.Message}"); }
        }
    }
}
