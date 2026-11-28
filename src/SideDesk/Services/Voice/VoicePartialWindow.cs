using System;
using System.Collections.Generic;

namespace SideDesk.Services.Voice;

/// <summary>
/// 段内滑动窗口（ADR-0014）：把"当前语音段自上次临时边界以来的音频"按固定节拍交给上层重解码。
///
/// <para><b>它只做音频记账，不做解码、不看文本</b>——解码在引擎里串行执行，文本归并由
/// <see cref="VoiceStabilizer"/> 负责。三者职责分离是为了让每一层都能独立单测。</para>
///
/// <para><b>窗口边界 = 分段器的临时边界</b>（见 <see cref="VoiceSegmenter.ProvisionalSegmentReady"/>）：
/// 边界处的音频已被 <c>CommitChunk</c> 定稿，窗口随即清空重来。加上分段器 15s 强制切段，
/// 窗口长度天然有界。</para>
///
/// <para><b>自适应降频</b>：<see cref="ReportDecodeCost"/> 收到单次解码耗时后，若耗时超过节拍的
/// 1.5 倍就放大间隔（最多到 4 倍），低于一半则收回来。这是"连续长句不把 CPU 打满"的保险——
/// 宁可出字慢一点，也不能让解码队列恒有积压。</para>
///
/// <para>线程约定：<see cref="Feed"/> 在音频线程调用（只做追加 + 计数，极廉价）；
/// <see cref="DecodeRequested"/> 在调用线程上触发，接收方须自行外抛到解码链。</para>
/// </summary>
public sealed class VoicePartialWindow
{
    private readonly int _baseIntervalMs;
    private readonly int _hotZoneMs;
    private readonly int _maxWindowMs;

    private readonly object _gate = new();
    private readonly List<byte[]> _frames = new();
    private int _framesSinceEmit;
    private int _intervalMs;
    private int _revision;

    /// <summary>每帧字节数（与分段器一致：30ms @16k/16bit/mono）</summary>
    private const int FrameBytes = VoiceSegmenter.FrameBytes;
    private const int FrameMs = VoiceSegmenter.FrameMs;

    /// <summary>降频下限：节拍最小 200ms（再快也只是重复解码同一段音频）</summary>
    private const int MinIntervalMs = 200;

    /// <param name="decodeIntervalMs">基础节拍（毫秒）</param>
    /// <param name="hotZoneMs">热区长度：窗口超过它时就进入"依赖降频"区间（当前实现仅用于强制触发的判据）</param>
    /// <param name="maxWindowMs">窗口上限：超过即强制触发一次解码并清空起点（防连续长句无限累积）</param>
    public VoicePartialWindow(int decodeIntervalMs = 400, int hotZoneMs = 1500, int maxWindowMs = 8000)
    {
        _baseIntervalMs = Math.Max(MinIntervalMs, decodeIntervalMs);
        _intervalMs = _baseIntervalMs;
        _hotZoneMs = Math.Max(_intervalMs, hotZoneMs);
        _maxWindowMs = Math.Max(_hotZoneMs, maxWindowMs);
    }

    /// <summary>当前节拍（毫秒）——供日志与测试观察自适应效果</summary>
    public int IntervalMs { get { lock (_gate) return _intervalMs; } }

    /// <summary>到达解码节拍时触发；参数 pcm 归接收方所有（已是独立数组），revision 单调递增。</summary>
    public event Action<byte[], int>? DecodeRequested;

    /// <summary>语音段开始：清空窗口</summary>
    public void OnSpeechStart() => Clear();

    /// <summary>段内临时边界：该边界前的音频已定稿，窗口清空重来</summary>
    public void OnBoundary() => Clear();

    /// <summary>会话结束</summary>
    public void Reset() => Clear();

    /// <summary>喂入一帧语音（音频线程调用；只追加与计数）</summary>
    public void Feed(byte[] frame, int count)
    {
        if (frame == null || count <= 0) return;
        byte[]? snapshot = null;
        int rev = 0;

        lock (_gate)
        {
            var copy = new byte[count];
            Buffer.BlockCopy(frame, 0, copy, 0, count);
            _frames.Add(copy);
            _framesSinceEmit++;

            int windowMs = _frames.Count * FrameMs;
            int framesPerEmit = Math.Max(1, _intervalMs / FrameMs);
            bool due = _framesSinceEmit >= framesPerEmit;
            if (due)
            {
                snapshot = FlattenLocked();
                rev = ++_revision;
                _framesSinceEmit = 0;
                if (windowMs >= _maxWindowMs)
                {
                    // 超上限：已交付的音频不再参与后续重解码（起点前移），避免长句无限重解
                    _frames.Clear();
                }
            }
        }

        if (snapshot != null) DecodeRequested?.Invoke(snapshot, rev);
    }

    /// <summary>
    /// 上报单次解码耗时（毫秒），据此调整节拍：耗时长则降频，快则收回。
    /// 只在会话内的解码线程调用。
    /// </summary>
    public void ReportDecodeCost(long elapsedMs)
    {
        lock (_gate)
        {
            if (elapsedMs > _intervalMs * 1.5)
                _intervalMs = Math.Min(_baseIntervalMs * 4, _intervalMs * 2);
            else if (elapsedMs < _intervalMs * 0.5 && _intervalMs > _baseIntervalMs)
                _intervalMs = Math.Max(_baseIntervalMs, _intervalMs / 2);
        }
    }

    private byte[] FlattenLocked()
    {
        int total = 0;
        foreach (var f in _frames) total += f.Length;
        var buf = new byte[total];
        int off = 0;
        foreach (var f in _frames) { Buffer.BlockCopy(f, 0, buf, off, f.Length); off += f.Length; }
        return buf;
    }

    private void Clear()
    {
        lock (_gate)
        {
            _frames.Clear();
            _framesSinceEmit = 0;
            _intervalMs = _baseIntervalMs;
            _revision = 0;
        }
    }
}
