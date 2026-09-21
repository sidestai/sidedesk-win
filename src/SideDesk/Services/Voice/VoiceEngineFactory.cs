namespace SideDesk.Services.Voice;

/// <summary>
/// 语音引擎工厂（issue #44，双引擎策略的决策点）：
/// 设置 VoiceEngine = auto（默认）/ whisper / sapi +
/// 可用性预检（模型随包就位）决定实现——
/// - auto：模型就位优先 Whisper（新装 Win11 缺 SAPI 组件时也能用），否则回落 SAPI（零下载兜底）
/// - 决策结果写日志（含原因），排障第一锚点
/// </summary>
public static class VoiceEngineFactory
{
    public static IVoiceRecognizer Create()
    {
        var pref = ((System.Windows.Application.Current as App)?.AppSettings?.VoiceEngine ?? "auto").Trim().ToLowerInvariant();
        bool modelPresent = WhisperVoiceRecognizer.IsModelPresent();

        if (pref != "sapi" && modelPresent)
        {
            try
            {
                var whisper = new WhisperVoiceRecognizer();
                Framework.RuntimeLog.Info("Voice", $"选定引擎 whisper（pref={pref}，本地离线识别）");
                return whisper;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Warn("Voice", $"Whisper 创建失败，回落 SAPI：{ex.Message}");
            }
        }

        var sapi = new SapiVoiceRecognizer();
        Framework.RuntimeLog.Info("Voice",
            $"选定引擎 sapi（pref={pref}，modelPresent={modelPresent}，sapiAvailable={sapi.IsAvailable}）");
        return sapi;
    }
}
