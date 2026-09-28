using System;
using NAudio.Dsp;

namespace SideDesk.Services.Voice;

/// <summary>
/// 一帧 PCM 的频谱与频带能量（ADR-0015）：VAD 与降噪共用的底层。
///
/// <para><b>零新增依赖</b>：FFT 用 NAudio 自带（传递依赖 <c>NAudio.Core.dll</c> 里的
/// <c>NAudio.Dsp</c>），不引 NuGet、不自写。</para>
///
/// <para><b>关键取舍：不加窗、零填充到 512</b></para>
/// <list type="bullet">
/// <item><b>不加窗</b>：加窗后要做交叠相加才能无损还原，那会引入一帧算法延迟并打乱
/// 分段器固定的帧节拍；若改成"分析加窗、合成除窗"，Hann 两端恰好为 0，除不回来，帧边缘会爆。
/// 矩形窗下 <c>IFFT(mask · FFT(x))</c> 在 mask≡1 时**逐样本精确还原**——这条性质是降噪的
/// 安全底线（高信噪比时它必须完全透明），比抑制泄漏更重要。</item>
/// <item><b>零填充 480→512</b>：NAudio 的 FFT 要求 2 的幂。代价是帧边界不连续带来的频谱泄漏，
/// 对频带能量估计是轻微偏差，对本用途可接受。</item>
/// </list>
///
/// <para>全部缓冲在构造时分配，<see cref="Forward"/> / <see cref="InverseApply"/> 运行期
/// **零分配**——它们跑在音频回调线程上，GC 压力会直接变成爆音。</para>
/// </summary>
internal sealed class SpectralBands
{
    /// <summary>FFT 点数（2 的幂；帧只有 480 样本，其余补零）</summary>
    public const int FftSize = 512;

    /// <summary>一帧的样本数（960 字节 / 2）</summary>
    public const int SampleCount = VoiceSegmenter.FrameBytes / 2;

    /// <summary>频带数</summary>
    public const int BandCount = 24;

    /// <summary>FftSize/2，即有效 bin 数（不含 Nyquist 的折叠位）</summary>
    private const int BinCount = FftSize / 2;

    private const int FftOrder = 9;   // 2^9 = 512

    /// <summary>每个频带的起始 bin（含）</summary>
    private static readonly int[] BandStart = new int[BandCount];
    /// <summary>每个频带的结束 bin（不含）</summary>
    private static readonly int[] BandEnd = new int[BandCount];
    /// <summary>每个 bin 归属的频带（降噪按带乘增益用）</summary>
    private static readonly int[] BinBand = new int[BinCount];

    static SpectralBands()
    {
        // Mel 等分 80Hz~7800Hz：低频带窄、高频带宽，贴合语音能量分布。
        // 先算出严格递增的 25 个边界 bin，再据此填 BandStart/BandEnd/BinBand——
        // 三者必须互相一致，否则降噪按带乘的增益会与 VAD 按带算的能量对不上。
        const double lo = 80.0, hi = 7800.0;
        double loMel = ToMel(lo), hiMel = ToMel(hi);
        var edges = new int[BandCount + 1];
        for (int k = 0; k <= BandCount; k++)
        {
            int bin = FromMel(loMel + (hiMel - loMel) * k / BandCount);
            if (bin < 1) bin = 1;
            if (bin > BinCount) bin = BinCount;
            if (k > 0 && bin <= edges[k - 1]) bin = Math.Min(edges[k - 1] + 1, BinCount);
            edges[k] = bin;
        }
        edges[BandCount] = BinCount;   // 最高带必须盖到奈奎斯特：否则尾部 bin 无归属，
                                       // 降噪会给它们套上第 0 带的增益（静默的错误衰减）

        for (int b = 0; b < BandCount; b++)
        {
            int start = edges[b];
            int end = Math.Max(start + 1, edges[b + 1]);
            if (end > BinCount) end = BinCount;
            if (start >= BinCount) start = BinCount - 1;      // 极端配置下的兜底，不让带宽为 0
            BandStart[b] = start;
            BandEnd[b] = end;
            for (int i = start; i < end; i++) BinBand[i] = b;
        }
    }

    private static double ToMel(double f) => 2595.0 * Math.Log10(1.0 + f / 700.0);
    private static int FromMel(double mel) => (int)Math.Round((Math.Pow(10.0, mel / 2595.0) - 1.0) * 700.0 / (16000.0 / FftSize));

    private readonly Complex[] _spectrum = new Complex[FftSize];
    private readonly double[] _bands = new double[BandCount];

    /// <summary>上一帧的频带能量（只读，<see cref="BandCount"/> 个）</summary>
    public ReadOnlySpan<double> Bands => _bands;

    /// <summary>频带 b 的起始 bin（含），供测试核对频带布局</summary>
    public static int BandLowBin(int b) => BandStart[b];
    /// <summary>频带 b 的结束 bin（不含）</summary>
    public static int BandHighBin(int b) => BandEnd[b];

    /// <summary>时域帧 → 频带能量。少于 <see cref="SampleCount"/> 个样本时其余补零。</summary>
    public void Forward(byte[] pcm, int offset, int count)
    {
        int n = Math.Min(SampleCount, count / 2);
        for (int i = 0; i < n; i++)
        {
            short s = (short)(pcm[offset + i * 2] | (pcm[offset + i * 2 + 1] << 8));
            _spectrum[i].X = s;
            _spectrum[i].Y = 0f;
        }
        for (int i = n; i < FftSize; i++) { _spectrum[i].X = 0f; _spectrum[i].Y = 0f; }

        FastFourierTransform.FFT(true, FftOrder, _spectrum);

        for (int b = 0; b < BandCount; b++)
        {
            double sum = 0;
            int end = Math.Min(BandEnd[b], BinCount);
            for (int i = BandStart[b]; i < end; i++)
                sum += (double)_spectrum[i].X * _spectrum[i].X + (double)_spectrum[i].Y * _spectrum[i].Y;
            _bands[b] = sum;
        }
    }

    /// <summary>
    /// 按频带增益改写频谱并逆变换回时域，原地写回 PCM。
    /// <paramref name="bandGains"/> 全为 1.0 时**逐样本还原输入**（这是降噪透明性的保证）。
    /// </summary>
    public void InverseApply(ReadOnlySpan<double> bandGains, byte[] pcm, int offset, int count)
    {
        // 逐 bin 乘所属频带的增益。
        //
        // **必须同时乘共轭镜像**：NAudio 做的是全复数 FFT，数组里是 N 个 bin（正频 1..255、
        // 奈奎斯特 256、负频 257..511）。实信号的频谱本是对称的，只改前一半会破坏对称性，
        // 逆变换出来的是错的东西——实测表现为**放大 26 倍并削顶**，把识别结果变成一堆毫不相干的词。
        // （透传用例抓不到它：增益全为 1 时乘不乘都一样，所以必须另有"非均匀增益"的回归测试。）
        for (int i = 1; i < BinCount; i++)
        {
            float g = (float)bandGains[BinBand[i]];
            _spectrum[i].X *= g;
            _spectrum[i].Y *= g;
            int mirror = FftSize - i;          // 511..257：与 i 共轭的那一半
            _spectrum[mirror].X *= g;
            _spectrum[mirror].Y *= g;
        }
        // 直流与奈奎斯特（bin 0 与 bin 256）是自共轭的实点，各按相邻频带缩放即可
        _spectrum[0].X *= (float)bandGains[BinBand[1]];
        _spectrum[BinCount].X *= (float)bandGains[BinBand[BinCount - 1]];
        _spectrum[BinCount].Y *= (float)bandGains[BinBand[BinCount - 1]];

        FastFourierTransform.FFT(false, FftOrder, _spectrum);

        // **不要再除 N**：NAudio 的正向 FFT 已经在 forward 分支里做了 1/N 缩放，逆变换是未归一化的。
        // 再除一次会让整帧缩小 512 倍（实测踩到过：往返测试里样本 1375 → 3）。
        int n = Math.Min(SampleCount, count / 2);
        for (int i = 0; i < n; i++)
        {
            int v = (int)Math.Round(_spectrum[i].X);
            if (v > 32767) v = 32767; else if (v < -32768) v = -32768;
            pcm[offset + i * 2] = (byte)(v & 0xFF);
            pcm[offset + i * 2 + 1] = (byte)((v >> 8) & 0xFF);
        }
    }
}

/// <summary>
/// 逐带噪声底跟踪（ADR-0015）：VAD 与降噪各持一份独立实例，但**共用同一套更新规则**——
/// 抽出来是为了避免两处逻辑各自演化后出现"判定与抑制对不上"的隐性 bug。
///
/// <para>非对称更新：带能量**低于**当前底时快降（安静下来要立刻反映），**高于**底时慢升
/// （语音或突发噪声不该被立刻学成背景）。这与 <c>VoiceSegmenter._noiseFloor</c> 的"慢升快降"
/// 是同一个取舍，只是逐带做。</para>
/// </summary>
internal static class BandNoise
{
    /// <summary>就地更新一组噪声底。<paramref name="bands"/> 与 <paramref name="noise"/> 长度需一致。</summary>
    public static void Update(double[] noise, ReadOnlySpan<double> bands,
        double adaptDown, double adaptUp, double ceiling)
    {
        int n = Math.Min(noise.Length, bands.Length);
        for (int b = 0; b < n; b++)
        {
            double cur = noise[b];
            double target = bands[b];
            double rate = target < cur ? adaptDown : adaptUp;
            double next = cur + (target - cur) * rate;
            noise[b] = next > ceiling ? ceiling : next;
        }
    }
}
