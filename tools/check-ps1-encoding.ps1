# =============================================================================
# check-ps1-encoding.ps1 — PowerShell 脚本编码门禁（2026-10-18 定）
#
# 判据：**会在 Windows PowerShell 5.1 下执行的 .ps1，若含非 ASCII 字符，就必须带 UTF-8 BOM。**
#
# 为什么要有这道门禁：
#   Windows PowerShell 5.1 读 .ps1 时**按 BOM 判编码**；没有 BOM 就按 ANSI（本机代码页）
#   解码。脚本里只要有一个中文字面量或中文注释，就会被解成乱码——轻则文案变乱码，
#   重则**语法直接崩**（字符串引号被吃、块结构失配），进程起来即退。
#
#   2026-10-18 实测（Vcode 联调用例）：`tests/SideDesk.IntegrationTests/fixtures/
#   FakeVcodeAcpAgent.ps1` 存成 UTF-8 无 BOM，于是在 guest 上
#       The hash literal was incomplete. / Missing closing '}' in statement block.
#   替身一启动就退出，Vcode 侧只能看到 `acpState=failed / initialize 超时`——
#   **看起来像 Vcode 的 ACP 客户端坏了**，实际是替身根本没跑起来。
#   排查时差点据此去改 Vcode 仓的模块代码。
#
#   同一个坑那天还命中了 `tools/provision-win-node.ps1`（注释明写"在 guest 内以管理员
#   运行"）。两处都不是笔误，是**规则只存在于散文里、没有机器执行面**——所以修完实例
#   必须补这道门禁，否则第三个实例必然出现。
#
# 判据为什么是"含非 ASCII 才要求 BOM"而不是"一律要求 BOM"：
#   纯 ASCII 脚本在 5.1 与 7 下行为一致，强制 BOM 只会制造无意义的 diff 与噪音；
#   而且仓内现存大量无 BOM 的纯 ASCII 脚本（bash 侧工具居多）。把判据收窄到
#   "真有被误解码风险的脚本"，误报为零，才可能长期保留。
#
# 已知边界（有意为之）：
#   - 只判**编码形态**，不判脚本是否真能在 5.1 下跑通（后者要执行，超出静态门禁的能力）；
#   - 只扫 git 跟踪的 .ps1（`.claude/worktrees/` 下的副本、bin/obj 一律不扫）；
#   - 不追溯存量：本门禁上线时已把两处存量修好，故判据是**零容忍**而非棘轮基线。
#
# 退出码：存在违规 → 1；否则 0
# 用法：
#   powershell -ExecutionPolicy Bypass -File tools/check-ps1-encoding.ps1
#   powershell -ExecutionPolicy Bypass -File tools/check-ps1-encoding.ps1 -SelfTest
# =============================================================================
param([switch]$SelfTest)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

# 判据（纯函数，-SelfTest 直接驱动）：给定字节，判断是否违规
function Test-Violation {
    param([byte[]]$Bytes)
    if ($null -eq $Bytes -or $Bytes.Length -eq 0) { return $false }
    $hasBom = ($Bytes.Length -ge 3 -and $Bytes[0] -eq 0xEF -and $Bytes[1] -eq 0xBB -and $Bytes[2] -eq 0xBF)
    if ($hasBom) { return $false }          # 带 BOM：5.1 与 7 都按 UTF-8 读，安全
    # 无 BOM：只有含非 ASCII 字节才有被 ANSI 误解码的风险
    foreach ($b in $Bytes) { if ($b -gt 0x7F) { return $true } }
    return $false
}

if ($SelfTest) {
    Write-Host '=== check-ps1-encoding -SelfTest（判据阳性对照）==='
    $fail = 0
    function Assert($name, $actual, $expected) {
        if ($actual -eq $expected) { Write-Host "  ok   $name" }
        else { Write-Host "  FAIL $name：期望 $expected，实得 $actual"; $script:fail++ }
    }
    # 纯 ASCII 无 BOM → 不违规
    Assert '纯 ASCII 无 BOM' (Test-Violation ([Text.Encoding]::ASCII.GetBytes('Write-Host hi'))) $false
    # 中文无 BOM → 违规
    Assert '中文无 BOM' (Test-Violation ([Text.Encoding]::UTF8.GetBytes('Write-Host 中文'))) $true
    # 中文带 BOM → 不违规
    $bom = [byte[]](0xEF,0xBB,0xBF)
    $withBom = $bom + [Text.Encoding]::UTF8.GetBytes('Write-Host 中文')
    Assert '中文带 BOM' (Test-Violation $withBom) $false
    # 空文件 → 不违规
    Assert '空文件' (Test-Violation ([byte[]]@())) $false
    # 只有 BOM 无内容 → 不违规
    Assert '只有 BOM' (Test-Violation $bom) $false
    # 单个高位字节（无 BOM）→ 违规（边界：0x80）
    Assert '单字节 0x80 无 BOM' (Test-Violation ([byte[]](0x57,0x80,0x57))) $true
    # 全 ASCII 上界 0x7F → 不违规（边界）
    Assert '单字节 0x7F 无 BOM' (Test-Violation ([byte[]](0x57,0x7F,0x57))) $false
    if ($fail -gt 0) { Write-Host "自检失败：$fail 项"; exit 1 }
    Write-Host '自检通过：7/7'
    exit 0
}

Write-Host '=== check-ps1-encoding ==='

# 扫描面 = git 跟踪的 .ps1 ∪ **尚未跟踪的新 .ps1**（#769 实测的盲区）。
#
# 为什么必须并上未跟踪文件：原先只看 `git ls-files`，于是「本轮刚新建、还没 git add 的脚本」
# 完全不在扫描面上——本地跑全绿，push 之后 CI 才红。2026-10-18 实测：新增的
# tools/check-selftest.ps1 缺 BOM，本地 check-ps1-encoding 报「0 个」，CI 才拦下。
# 这类盲区最坏的地方是**它只对新增文件失效**，而新增文件恰恰是最需要检查的那批。
#
# worktrees 副本与 bin/obj 仍排除（那些是快照/产物，与 .claude 同款语义）。
$files = @()
Push-Location $Root
try {
    $tracked = & git ls-files '*.ps1' 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $tracked) {
        Write-Host '✗ 取不到 git 跟踪文件清单（git ls-files 失败）——本门禁依赖 git 索引'
        exit 1
    }
    $files = @($tracked | Where-Object { $_ -notmatch '^.claude/worktrees/' })

    # 未跟踪的新 .ps1：git ls-files --others 只列未跟踪文件（不含已忽略），
    # 再排除 worktrees / bin / obj / node_modules 等目录。
    $untracked = & git ls-files --others --exclude-standard '*.ps1' 2>$null
    if ($LASTEXITCODE -eq 0 -and $untracked) {
        $extra = @($untracked | Where-Object {
            $_ -notmatch '^(\.claude/|.*[\\/](bin|obj|node_modules)[\\/])'
        })
        if ($extra.Count -gt 0) {
            Write-Host ("    含未跟踪的新 .ps1 {0} 个（提交前也要过判据）" -f $extra.Count)
            $files = @($files) + @($extra)
        }
    }
} finally {
    Pop-Location
}

$violations = New-Object System.Collections.Generic.List[string]
foreach ($rel in $files) {
    $full = Join-Path $Root $rel
    if (-not (Test-Path $full)) { continue }
    $bytes = [System.IO.File]::ReadAllBytes($full)
    if (Test-Violation $bytes) { [void]$violations.Add($rel) }
}

Write-Host ("    扫描 .ps1 {0} 个；含非 ASCII 却无 BOM 的 {1} 个" -f $files.Count, $violations.Count)
foreach ($v in $violations) {
    Write-Host "✗ $v —— 含非 ASCII 但没有 UTF-8 BOM；Windows PowerShell 5.1 会按 ANSI 解码，中文会变乱码甚至语法崩"
}

if ($violations.Count -gt 0) {
    Write-Host ''
    Write-Host '修法（加 BOM，内容一字不改）：'
    Write-Host '  python3 -c "import io,sys;p=sys.argv[1];d=io.open(p,"rb").read();io.open(p,"wb").write(d if d.startswith(b"\xef\xbb\xbf") else b"\xef\xbb\xbf"+d)" <文件>'
    Write-Host '或编辑器里「另存为 UTF-8 with BOM」。仓库惯例：兑底档与 guest 内执行的 .ps1 一律带 BOM。'
    exit 1
}

Write-Host '通过：所有含非 ASCII 的 .ps1 都带 UTF-8 BOM'
exit 0
