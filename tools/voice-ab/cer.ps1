# =============================================================================
# cer.ps1 — 算语音识别的字错率（CER），用于 SideDesk ↔ 微信的 A/B 对比
#
# 用法：
#   powershell -ExecutionPolicy Bypass -File tools\voice-ab\cer.ps1 `
#       -Hypothesis tools\voice-ab\results\sidedesk.tsv
#   powershell -ExecutionPolicy Bypass -File tools\voice-ab\cer.ps1 `
#       -Hypothesis tools\voice-ab\results\wechat.tsv -Label 微信
#
# 输入格式（两个文件都是 TSV，取前两列，多余列忽略）：
#   基准：corpus/ground-truth.tsv      file <TAB> 正确文本
#   识别：<任意>.tsv                    file <TAB> 识别文本 [<TAB> ...]
#
# 为什么同时给两个 CER（报告里两个都要写）：
#   raw  —— 只去标点与空白。这是最严格的读数，但会把**数字写法差异**算成错：
#           SideDesk 带 ITN，会把「三点」写成「3点」、「三十万」写成「30万」，
#           这些不是识别错误，是同一个内容的两种写法。
#   norm —— 再把数字串（阿拉伯与中文数词）都折叠成一个占位符。
#           两种写法因此等价，露出"真正的听错"。
#   只报 raw 会冤枉带 ITN 的引擎，只报 norm 会掩盖"数字听错"（比如 3 听成 4），
#   所以两个都给，读者自己判断。
#
# 归一化是**对称施加在基准与识别两侧**的，所以中文数词误伤（「一起」里的「一」）
# 在两侧同时被折叠、互相抵消，不会凭空制造错误。
# =============================================================================
param(
    [Parameter(Mandatory = $true)][string]$Hypothesis,
    [string]$Reference,   # 留空则用脚本同目录下的 corpus\ground-truth.tsv（见下方解析：$PSScriptRoot 在 param 默认值里取不到）
    [string]$Label = 'SideDesk'
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($Reference)) {
    $Reference = Join-Path $PSScriptRoot 'corpus\ground-truth.tsv'
}
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

function Read-Tsv([string]$path) {
    if (-not (Test-Path $path)) { throw "找不到文件：$path" }
    $map = [ordered]@{}
    foreach ($line in [System.IO.File]::ReadAllLines($path, [System.Text.Encoding]::UTF8)) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $c = $line -split "`t"
        if ($c.Count -lt 2) { continue }
        $map[$c[0].Trim()] = $c[1].Trim()
    }
    $map
}

function Get-Normalized([string]$s, [bool]$foldNumbers) {
    if ($null -eq $s) { return '' }
    $t = $s.ToLowerInvariant()
    # 去所有标点与空白（中英文都去；识别文本里冒出标点是好事，不该算错）
    $t = [regex]::Replace($t, '[\p{P}\p{S}\s]', '')
    if ($foldNumbers) {
        # 必须用**一条**正则同时匹配阿拉伯数字与中文数词：分两步替换时，「30万」会先被数字规则
        # 吃成 <NUM>、剩下的「万」再被数词规则吃一次，得到两个占位符；而基准里的「三十万」只折叠成
        # 一个——两侧不等价，norm 反而比 raw 更差。（这是实测踩到并修掉的。）
        $t = [regex]::Replace($t, '[0-9零一二三四五六七八九十百千万亿两]+', '<NUM>')
    }
    $t
}

# 编辑距离（两行滚动，省内存）
function Get-EditDistance([string]$a, [string]$b) {
    $n = $b.Length
    $prev = New-Object 'int[]' ($n + 1)
    $cur  = New-Object 'int[]' ($n + 1)
    for ($j = 0; $j -le $n; $j++) { $prev[$j] = $j }

    for ($i = 1; $i -le $a.Length; $i++) {
        $cur[0] = $i
        for ($j = 1; $j -le $n; $j++) {
            $cost = if ($a[$i - 1] -eq $b[$j - 1]) { 0 } else { 1 }
            $del = $prev[$j] + 1
            $ins = $cur[$j - 1] + 1
            $sub = $prev[$j - 1] + $cost
            $cur[$j] = [Math]::Min([Math]::Min($del, $ins), $sub)
        }
        $tmp = $prev; $prev = $cur; $cur = $tmp
    }
    return $prev[$n]
}

$ref = Read-Tsv $Reference
$hyp = Read-Tsv $Hypothesis

Write-Host ("=== CER 对比：{0} ===" -f $Label)
Write-Host ("基准 {0}   识别 {1}" -f $Reference, $Hypothesis)
Write-Host ''
Write-Host ("{0,-16} {1,7} {2,7}  {3}" -f 'file', 'raw', 'norm', '识别文本')
Write-Host ('-' * 100)

$sumRaw = 0; $sumNorm = 0; $sumLen = 0; $sumRefRaw = 0; $count = 0
foreach ($file in $ref.Keys) {
    if (-not $hyp.Contains($file)) {
        Write-Host ("{0,-16} {1}" -f $file, '（无识别结果）')
        continue
    }
    $r = $ref[$file]; $h = $hyp[$file]

    $rn = Get-Normalized $r $false; $hn = Get-Normalized $h $false
    $rf = Get-Normalized $r $true;  $hf = Get-Normalized $h $true

    $dRaw  = Get-EditDistance $rn $hn
    $dNorm = Get-EditDistance $rf $hf
    $len   = [Math]::Max(1, $rf.Length)

    $sumRaw += $dRaw; $sumNorm += $dNorm; $sumLen += $len; $count++
    # 汇总分母只累加**真正比对过**的条目：否则基准里那些"本次没跑"的文件会把分母撑大、
    # 把汇总 CER 稀释成好看的数字（这是实测踩到并修掉的）
    $sumRefRaw += $rn.Length

    Write-Host ("{0,-16} {1,7:P1} {2,7:P1}  {3}" -f `
        $file, ($dRaw / [Math]::Max(1, $rn.Length)), ($dNorm / $len), $h)
}

Write-Host ('-' * 100)
if ($count -gt 0) {
    Write-Host ("{0,-16} {1,7:P1} {2,7:P1}  (汇总，共 {3} 条)" -f `
        $Label, ($sumRaw / [Math]::Max(1, $sumRefRaw)), ($sumNorm / [Math]::Max(1, $sumLen)), $count)
}
Write-Host ''
Write-Host '注：raw 含数字写法差异（ITN），norm 已把数字写法折叠等价——两者一起看才不会被写法差异误导。'
