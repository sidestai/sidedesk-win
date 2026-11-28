using System;
using System.IO;
using System.Text;

namespace SideDesk.Services.Voice;

/// <summary>
/// 会话录音（开发/评测用）：把麦克风 PCM 落成 WAV，供真人语音语料库与 CER 对比使用。
///
/// <para><b>默认完全不启用</b>：只有设置了环境变量 <c>SIDESK_VOICE_CAPTURE_DIR</c> 才会录音。
/// 正式运行从不设这个变量，所以它对产品行为零影响——不会多占磁盘、不会多一次 IO，
/// 也不会出现"用户的语音被悄悄存下来"这种事。</para>
///
/// <para><b>为什么需要它</b>：应用原本不落盘任何音频（唯一的 .wav 是 Whisper 的内部临时文件），
/// 于是"我刚才说的那句识别错了"这种事**无法复盘**——没有音频就没法重跑、没法喂给微信做 A/B、
/// 也没法沉淀成回归语料。录音与识别结果出自**同一次会话**，也就不存在事后补录时的对齐问题。</para>
///
/// <para>每次会话产出两个文件（同名前缀）：</para>
/// <list type="bullet">
/// <item><c>capture-&lt;时间戳&gt;.wav</c> —— 16k/16bit/单声道规范头 WAV</item>
/// <item><c>capture-&lt;时间戳&gt;.txt</c> —— 本次会话最终的识别文本</item>
/// </list>
/// <para>另有 <c>capture-index.tsv</c> 追加 <c>文件名&lt;TAB&gt;识别文本</c>，可直接当
/// <c>tools/voice-ab/cer.ps1 -Hypothesis</c> 的输入。</para>
///
/// <para><b>写入发生在音频回调线程上</b>，所以 <see cref="Append"/> 必须廉价：只做一次
/// <c>FileStream.Write</c>（带缓冲，不逐次 Flush）。</para>
/// </summary>
public sealed class VoiceSessionRecorder : IDisposable
{
    /// <summary>启用开关：环境变量指向输出目录即开启；未设置或为空则关闭。</summary>
    public static string? CaptureDir =>
        Environment.GetEnvironmentVariable("SIDESK_VOICE_CAPTURE_DIR") is { Length: > 0 } d ? d : null;

    /// <summary>当前是否启用录音（UI/日志用）</summary>
    public static bool IsEnabled => CaptureDir != null;

    private readonly object _gate = new();
    private readonly string _wavPath;
    private readonly string _txtPath;
    private readonly string _fileName;
    private readonly FileStream _file;
    private readonly int _sampleRate;
    private readonly int _channels;
    private readonly int _bits;
    private long _dataBytes;
    private bool _finished;
    private bool _disposed;

    private VoiceSessionRecorder(string dir, int sampleRate, int channels, int bits)
    {
        _sampleRate = sampleRate;
        _channels = channels;
        _bits = bits;
        _fileName = $"capture-{DateTime.Now:yyyyMMdd-HHmmss-fff}.wav";
        _wavPath = Path.Combine(dir, _fileName);
        _txtPath = Path.ChangeExtension(_wavPath, ".txt");

        _file = new FileStream(_wavPath, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16);
        WriteHeader(0);   // 先占位，Finish 时回填真实长度
    }

    /// <summary>
    /// 开始一次录音；未启用或建文件失败时返回 <c>null</c>（**绝不因录音失败影响识别主流程**）。
    /// </summary>
    public static VoiceSessionRecorder? TryStart(int sampleRate, int channels, int bits)
    {
        var dir = CaptureDir;
        if (dir == null) return null;
        try
        {
            Directory.CreateDirectory(dir);
            var r = new VoiceSessionRecorder(dir, sampleRate, channels, bits);
            Framework.RuntimeLog.Info("Voice", $"会话录音已开启：{r._wavPath}");
            return r;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("Voice", $"会话录音开启失败（不影响识别）：{ex.Message}");
            return null;
        }
    }

    /// <summary>追加一段 PCM（音频回调线程调用，必须廉价）。</summary>
    public void Append(byte[] buffer, int offset, int count)
    {
        if (count <= 0) return;
        lock (_gate)
        {
            if (_disposed || _finished) return;
            try
            {
                _file.Write(buffer, offset, count);
                _dataBytes += count;
            }
            catch (Exception ex)
            {
                // 磁盘满/句柄失效等：停掉录音，但不打断识别
                Framework.RuntimeLog.Warn("Voice", $"会话录音写入失败，已停止录音：{ex.Message}");
                _finished = true;
            }
        }
    }

    /// <summary>
    /// 收尾：回填 WAV 头、写出识别文本、追加索引行。
    /// <paramref name="recognizedText"/> 为本次会话的最终识别结果。
    /// </summary>
    public void Finish(string recognizedText)
    {
        lock (_gate)
        {
            if (_disposed || _finished) return;
            _finished = true;
            try
            {
                _file.Seek(0, SeekOrigin.Begin);
                WriteHeader((int)Math.Min(_dataBytes, int.MaxValue));
                _file.Flush();
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Warn("Voice", $"会话录音收尾失败：{ex.Message}");
            }
            finally
            {
                try { _file.Dispose(); } catch { }
            }

            try
            {
                File.WriteAllText(_txtPath, recognizedText ?? "", new UTF8Encoding(false));
                var index = Path.Combine(Path.GetDirectoryName(_wavPath)!, "capture-index.tsv");
                if (!File.Exists(index))
                    File.WriteAllText(index, "file\ttext\r\n", new UTF8Encoding(false));
                File.AppendAllText(index, $"{_fileName}\t{recognizedText}\r\n", new UTF8Encoding(false));
                Framework.RuntimeLog.Info("Voice", $"会话录音完成：{_fileName}（{_dataBytes / 2 / _sampleRate} 秒）");
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Warn("Voice", $"会话录音索引写入失败：{ex.Message}");
            }
        }
    }

    /// <summary>只写 RIFF 头（占位长度 0，Finish 时以真实长度重写）。</summary>
    private void WriteHeader(int dataLen)
    {
        int byteRate = _sampleRate * _channels * _bits / 8;
        short blockAlign = (short)(_channels * _bits / 8);
        using var w = new BinaryWriter(_file, Encoding.ASCII, leaveOpen: true);
        w.Write(Encoding.ASCII.GetBytes("RIFF"));
        w.Write(36 + dataLen);
        w.Write(Encoding.ASCII.GetBytes("WAVE"));
        w.Write(Encoding.ASCII.GetBytes("fmt "));
        w.Write(16);
        w.Write((short)1);                  // PCM
        w.Write((short)_channels);
        w.Write(_sampleRate);
        w.Write(byteRate);
        w.Write(blockAlign);
        w.Write((short)_bits);
        w.Write(Encoding.ASCII.GetBytes("data"));
        w.Write(dataLen);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            // 必须先 Finish 再置 _disposed：Finish 自己会因 _disposed 为真而直接返回，
            // 顺序反了会让"没走 Finish 就释放"这条路径永远收不了尾（WAV 头停在长度 0）。
            if (!_finished) Finish("");
            _disposed = true;
            try { _file.Dispose(); } catch { }
        }
    }
}
