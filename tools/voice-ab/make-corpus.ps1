# =============================================================================
# make-corpus.ps1 — 生成语音 A/B 对比用的固定语料（ADR-0014 / docs/voice-wechat-gap.md）
#
# 产出：corpus/clip01.wav ... clip03.wav  +  corpus/ground-truth.tsv（文件名 <TAB> 基准文本）
#
# 合成用硅基流动（SiliconFlow）的 FunAudioLLM/CosyVoice2-0.5B。
#   为什么不用系统自带 TTS：本机只有 Microsoft Huihui 这类旧式拼接音色，机械到失真，
#   两边都识别不好，比出来的差异反映的是"TTS 太假"而不是两个系统的水平。
#   为什么不用 fnlp/MOSS-TTSD-v0.5：它是**双人对话**合成模型，本测试是单人口播听写。
#
# 语音 key 从环境变量读，**不写进仓库**：SILICONFLOW_API_KEY
#
# 用法：
#   $env:SILICONFLOW_API_KEY = 'sk-...'
#   powershell -ExecutionPolicy Bypass -File tools\voice-ab\make-corpus.ps1
# =============================================================================
param(
    [string]$OutDir = (Join-Path $PSScriptRoot 'corpus'),
    [string]$Model  = 'FunAudioLLM/CosyVoice2-0.5B',
    [string]$Voice  = 'FunAudioLLM/CosyVoice2-0.5B:alex',
    [double]$Speed  = 1.0
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$apiKey = $env:SILICONFLOW_API_KEY
if ([string]::IsNullOrWhiteSpace($apiKey)) {
    throw '未设置 SILICONFLOW_API_KEY 环境变量（合成语音用的密钥，不入库）'
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$SampleRate = 16000   # 与 SideDesk 的冻结音频协议一致，侧链无需重采样

# 三段的设计意图，每段针对一个具体维度：
#   clip01 短句      —— 基线：干净短句两边的上限
#   clip02 数字+结巴 —— 数字/量词是 ASR 差异高发区；叠字看两边的去重复能力
#   clip03 长句改口  —— 长依赖 + 中途改口，看长距离上下文与"说完又改"的处理
$clips = @(
    @{ File = 'clip01.wav'; Text = '嗯，明天下午三点我们开个会，讨论一下新版本什么时候上线。' },
    @{ File = 'clip02.wav'; Text = '那个那个，我我我觉得这个方案可以，预算大概是三十万左右，周期两个月。' },
    @{ File = 'clip03.wav'; Text = '我们下周三，不对，是下周四去杭州出差，主要是跟客户确认第二季度的交付节点，顺便把上次遗留的两个问题一起过一遍。' }
)

# ---------------------------------------------------------------------------
# 取的是 response_format='pcm'：服务端直接返回裸 16bit LE PCM，没有 RIFF 头、没有元数据块。
#
# 为什么不取 wav 再解析：服务端返回的 wav 是**流式占位头**——RIFF 与 data 的长度字段都是
# 未回填的 0xFFFFFFxx，且 data 前还多一个 122 字节的 LIST/INFO（AIGC 标识）块。
# 要么信长度（错），要么按块遍历（要手写字节解析，容易错），要么像这里一样绕开整个问题。
# 这里自己拼一个规范头的代价是 44 字节常量，换来"不可能解析错"。
#
# 规范头还顺带满足第二件事：语料要交给播放器喂虚拟声卡给微信（见 docs/voice-ab-wechat.md），
# 占位长度会让部分播放器截断播放。
# ---------------------------------------------------------------------------
function Write-CanonicalWav {
    param([byte[]]$Pcm, [string]$Path, [int]$Rate)

    if ($Pcm.Length -lt 320) { throw "PCM 过短（$($Pcm.Length) 字节），多半是错误信息被当成了音频" }
    if ($Pcm.Length % 2 -ne 0) { throw "PCM 字节数为奇数（$($Pcm.Length)），不是 16bit 样本序列" }

    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)
    $ascii = [System.Text.Encoding]::ASCII
    $bw.Write($ascii.GetBytes('RIFF'))
    $bw.Write([uint32](36 + $Pcm.Length))
    $bw.Write($ascii.GetBytes('WAVE'))
    $bw.Write($ascii.GetBytes('fmt '))
    $bw.Write([uint32]16)                 # PCM 的 fmt 块固定 16 字节
    $bw.Write([uint16]1)                  # 格式：1 = PCM
    $bw.Write([uint16]1)                  # 声道：单声道
    $bw.Write([uint32]$Rate)              # 采样率
    $bw.Write([uint32]($Rate * 2))        # 字节率 = 采样率 × 声道 × 位深/8
    $bw.Write([uint16]2)                  # 块对齐 = 声道 × 位深/8
    $bw.Write([uint16]16)                 # 位深
    $bw.Write($ascii.GetBytes('data'))
    $bw.Write([uint32]$Pcm.Length)
    $bw.Write($Pcm)
    $bw.Flush()
    [System.IO.File]::WriteAllBytes($Path, $ms.ToArray())
    $bw.Dispose()
}

$rows = @()
foreach ($c in $clips) {
    $path = Join-Path $OutDir $c.File
    $body = @{
        model           = $Model
        input           = $c.Text
        voice           = $Voice
        response_format = 'pcm'
        sample_rate     = $SampleRate
        speed           = $Speed
    } | ConvertTo-Json -Compress

    $resp = Invoke-WebRequest -Uri 'https://api.siliconflow.cn/v1/audio/speech' -Method Post `
        -Headers @{ Authorization = "Bearer $apiKey" } `
        -ContentType 'application/json; charset=utf-8' `
        -Body ([System.Text.Encoding]::UTF8.GetBytes($body)) `
        -TimeoutSec 180 -UseBasicParsing

    $pcm = $resp.Content
    if ($pcm -is [string]) { throw "服务端返回了文本而不是音频：$pcm" }   # 报错 JSON 走到了 200 分支

    Write-CanonicalWav -Pcm $pcm -Path $path -Rate $SampleRate
    Write-Host ("  {0}  {1,7:N0} B PCM  ≈{2}s  ← {3}" -f `
        $c.File, $pcm.Length, [math]::Round($pcm.Length / 2 / $SampleRate, 2), $c.Text.Substring(0, [Math]::Min(14, $c.Text.Length)))

    $rows += ("{0}`t{1}" -f $c.File, $c.Text)
}

# 基准文本与语料同目录：改语料必须同步改基准，否则 CER 无意义
$gt = Join-Path $OutDir 'ground-truth.tsv'
[System.IO.File]::WriteAllText($gt, ($rows -join "`r`n") + "`r`n", (New-Object System.Text.UTF8Encoding($false)))
Write-Host ("[voice-ab] 语料完成: {0}" -f $OutDir)
Write-Host ("[voice-ab] 模型/音色: {0} / {1}" -f $Model, $Voice)
