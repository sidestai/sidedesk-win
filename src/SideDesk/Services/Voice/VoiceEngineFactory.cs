namespace SideDesk.Services.Voice;

/// <summary>
/// 语音引擎工厂（issue #44/#83，多引擎策略的决策点）：
/// 设置 VoiceEngine = auto（默认）/ sensevoice / whisper / sapi +
/// 可用性预检（模型随包就位）决定实现——
/// - auto：SenseVoice（五家横评冠军：240MB/0.2s/ITN+标点）→ Whisper → SAPI（零下载兜底）
/// - 显式指定引擎时仍做可用性预检，模型缺失回落下一档并写日志（排障第一锚点）
/// </summary>
public static class VoiceEngineFactory
{
    public static IVoiceRecognizer Create()
    {
        var pref = ((System.Windows.Application.Current as App)?.AppSettings?.VoiceEngine ?? "auto").Trim().ToLowerInvariant();

        // ① SenseVoice：横评主力（#83：体积 1/5、速度快 12 倍、ITN+标点）
        if (pref is "auto" or "sensevoice" && SenseVoiceRecognizer.IsModelPresent())
        {
            try
            {
                var sv = new SenseVoiceRecognizer();
                Framework.RuntimeLog.Info("Voice", $"选定引擎 sensevoice（pref={pref}，本地离线识别，五家横评主力）");
                return sv;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Warn("Voice", $"SenseVoice 创建失败，回落下一档：{ex.Message}");
            }
        }

        // ② Whisper：Foundry Local（模型随包）
        if (pref is "auto" or "whisper" && WhisperVoiceRecognizer.IsModelPresent())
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

        // ③ SAPI：零依赖兜底
        var sapi = new SapiVoiceRecognizer();
        Framework.RuntimeLog.Info("Voice",
            $"选定引擎 sapi（pref={pref}，sensevoiceModel={SenseVoiceRecognizer.IsModelPresent()}，whisperModel={WhisperVoiceRecognizer.IsModelPresent()}，sapiAvailable={sapi.IsAvailable}）");
        return sapi;
    }
}
