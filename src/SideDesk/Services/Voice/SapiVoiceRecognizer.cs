using System.IO;
using System.Globalization;
using System.Speech.AudioFormat;
using System.Speech.Recognition;

namespace SideDesk.Services.Voice;

/// <summary>
/// SAPI 引擎实现（issue #44）：原 NativeModePanel 内嵌的 System.Speech 逻辑整体搬入——
/// 作为双引擎策略的兜底（零下载、无需模型文件；但新装 Win11 可能缺语音组件导致构造失败）。
/// SAPI 特有物全部内部化：DictationGrammar 语法、输入设备切换、远程流结束后的麦克风恢复
/// （原 _pendingRestoreMic 机制）、RecognizeCompleted 收尾回调。
/// </summary>
public sealed class SapiVoiceRecognizer : IVoiceRecognizer
{
    private readonly SpeechRecognitionEngine? _engine;
    private bool _pendingRestoreMic; // 远程流会话结束后恢复默认麦克风（否则本地录音失效）

    public string Name => "sapi";

    /// <summary>构造成功且可用（新装 Win11 缺语音组件时为 false，工厂据此回落）</summary>
    public bool IsAvailable => _engine != null;

    /// <summary>接口契约成员：SAPI 逐句给出终态结果，没有"未定稿"概念，故不支持流式中间结果（ADR-0014）</summary>
    public bool SupportsPartialResults => false;

    public event Action<string>? SentenceRecognized;
    public event Action? Completed;

    /// <summary>接口契约成员：SAPI 不产快照（编排层走 SentenceRecognized 追加路径），故永不触发</summary>
#pragma warning disable CS0067 // 接口契约要求声明，但 SAPI 档位没有快照来源
    public event Action<VoiceTranscript>? TranscriptChanged;
#pragma warning restore CS0067

    /// <summary>接口契约成员：SAPI 不暴露逐帧能量，永不触发（按钮声波动画在 SAPI 兜底档保持待机脉动，见 #84）</summary>
#pragma warning disable CS0067 // 接口契约要求声明，但 SAPI 档位没有能量回调源
    public event Action<double>? InputLevel;
#pragma warning restore CS0067

    public SapiVoiceRecognizer()
    {
        try
        {
            _engine = new SpeechRecognitionEngine(new CultureInfo("zh-CN"));
            _engine.LoadGrammar(new DictationGrammar());
            _engine.SpeechRecognized += (_, e) => SentenceRecognized?.Invoke(e.Result.Text);
            _engine.RecognizeCompleted += (_, _) =>
            {
                if (_pendingRestoreMic)
                {
                    _pendingRestoreMic = false;
                    try { _engine.SetInputToDefaultAudioDevice(); }
                    catch (Exception ex) { Framework.RuntimeLog.Warn("Voice", $"SAPI 恢复麦克风失败: {ex.Message}"); }
                }
                Completed?.Invoke();
            };
            _engine.SetInputToDefaultAudioDevice();
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("Voice", $"SAPI 引擎初始化失败（将回落/不可用）: {ex.Message}");
            _engine = null;
        }
    }

    public void StartMic()
    {
        try { _engine?.RecognizeAsync(RecognizeMode.Multiple); }
        catch (Exception ex) { Framework.RuntimeLog.Warn("Voice", $"SAPI 启动识别失败: {ex.Message}"); }
    }

    public void StartStream(Stream pcm)
    {
        if (_engine == null) return;
        _pendingRestoreMic = true; // 远程流喂入后必须切回默认麦克风（收尾时执行）
        // 冻结协议：16kHz/16bit/单声道裸 PCM
        _engine.SetInputToAudioStream(pcm,
            new SpeechAudioFormatInfo(VoiceFormat.SampleRate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        _engine.RecognizeAsync(RecognizeMode.Multiple);
    }

    /// <summary>SAPI 的收尾本就异步（RecognizeAsyncStop 后在事件线程触发 RecognizeCompleted），
    /// 与接口契约一致：调用方 await 后 Completed 可能稍后到达（UI 复位由 Completed 驱动，语义与原实现一致）</summary>
    public Task StopAsync()
    {
        try { _engine?.RecognizeAsyncStop(); }
        catch (Exception ex) { Framework.RuntimeLog.Warn("Voice", $"SAPI 停止识别失败: {ex.Message}"); }
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        try { _engine?.Dispose(); }
        catch { /* 释放失败不阻塞 */ }
    }
}
