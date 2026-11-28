# =============================================================================
# run-gates.ps1 — 十六道脚本门禁的统一入口 + 逐道上报为 PR 的独立 check（#603）
#
# 为什么需要它：门禁原先塞在**一个 step** 里串行跑（拆文件前在 ci.yml，现由 verify.yml 的 gates 作业调用），PR 的 Checks
# 列表上只留一条 `gates`。门禁一红，从列表看不出是**哪一道**，必须点进 job 日志翻 ::group::
# 分区——门禁的原子信息被一个 step 的聚合结论吞掉了，而门禁数量只会越长越贵。代价落在三处：
#   ① 人 —— `gh pr checks <N>` 只回一条 `gates failure`，定位要跳日志；
#   ② 自动化 —— auto-fix / 审计拿到同一个粒度，无法只针对红的那道做归因；
#   ③ 审计 —— 历史红灯无法按门禁归类做趋势。
#
# 本脚本把「清单 / 执行 / 上报」三件事收到一处：
#   · 清单：$GateCatalog 是本仓库门禁的**唯一出处**（workflow 不再硬编码脚本路径，清单漂移
#     只剩一处可漂；SelfTest 会逐条断言脚本真实存在，改名漏登记即变红）；
#   · 执行：逐道串行、::group:: 分区、$LASTEXITCODE 每次显式归零防串味——语义与改动前的
#     内联 step 完全一致，只是从 workflow 搬进了脚本；
#   · 上报：逐道用 GitHub Checks API 建一个独立的 check run（`门禁/<短名>`），PR 的 Checks
#     列表因此逐道可见，`gh pr checks` 也能按道归因。
#
# ⚠️ 上报是**配角**（取舍同 reclaim.yml 的 reclaim 作业）：上报失败只 ::warning::，既不把绿门禁
#   判红，也不掩盖红门禁——本脚本的退出码**只**由门禁自身的退出码决定。这条边界有 SelfTest
#   阳性对照（判据函数 + 触发条件函数各自单测，不靠"看日志觉得对"）。
#
# ⚠️ 能力边界（如实写清，不装作比实际更强）：
#   · summary 取的是门禁脚本经 PowerShell 6 号信息流（Write-Host）产生的尾部输出。**直接写
#     [Console]::WriteLine 的输出不进 summary**（绕开了 PowerShell 流），但在 job 日志里照常
#     可见——summary 是定位用的便利品，job 日志才是唯一权威；
#   · summary 截尾（$SummaryChars）：摘要是"一眼看尾巴"，不是证据；
#   · check run 挂的是 `github.sha`——PR 事件下即 merge commit，与原生作业的 check 同源，
#     故与它们并列出现在同一个 PR Checks 列表里；push 事件下挂在该提交上（无 PR 也不报错）。
#
# 上报触发条件：GH_TOKEN + GITHUB_REPOSITORY + GITHUB_SHA 三者齐备才上报。本地裸跑（无 token）
#   自动跳过上报、只做执行与日志——本地等价命令不必带开关，也不会误发 check。
#
# 用法：
#   powershell -ExecutionPolicy Bypass -File tools/run-gates.ps1            # 本地：跑全部，不上报
#   powershell -ExecutionPolicy Bypass -File tools/run-gates.ps1 -SelfTest  # 阳性对照
# 退出码：0 = 全部门禁通过；1 = 有门禁未通过（上报失败不改变这个结论）
# =============================================================================
[CmdletBinding()]
param(
    [switch]$SelfTest,
    # 覆盖 CI 注入的环境变量。只有 SelfTest 与手工排查会用到，正常调用不传。
    [string]$Repo = '',
    [string]$HeadSha = ''
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

# check run 的 summary 上限（字符）。GitHub 侧硬限 65535，这里刻意压到 4k：summary 是
# "一眼看尾巴"的定位品，不是证据；完整的输出留在 job 日志（保留期由 check-cost 管）。
$SummaryChars = 4000

# ---------- 门禁清单（唯一出处，数组顺序即执行顺序） ----------
# 短名会成为 PR Checks 列表上的 check 名（`门禁/<短名>`）。用中文——check 名属 CI 自动生成的
# 协作内容，与仓库语言规范一致（红线 #9；分支名/代码标识符才不强制）。
# 新增门禁 = 往这里加一行；同时在 AGENTS.md 常用命令与 docs/workflow.md 的 CI 行补一笔。
$GateCatalog = @(
    [pscustomobject]@{ Name = '门禁/i18n';       Script = 'tools/i18n/check-i18n.ps1' },
    [pscustomobject]@{ Name = '门禁/注册表';      Script = 'tools/check-registry.ps1' },
    [pscustomobject]@{ Name = '门禁/视觉';        Script = 'tools/check-style.ps1' },
    [pscustomobject]@{ Name = '门禁/接线';        Script = 'tools/check-wiring.ps1' },
    [pscustomobject]@{ Name = '门禁/解耦';        Script = 'tools/check-ui-decoupling.ps1' },
    [pscustomobject]@{ Name = '门禁/皮肤耦合';    Script = 'tools/check-theme-coupling.ps1' },
    [pscustomobject]@{ Name = '门禁/YAML 声明';   Script = 'tools/check-ui-yaml.ps1' },
    [pscustomobject]@{ Name = '门禁/模块清单';    Script = 'tools/check-module-manifest.ps1' },
    [pscustomobject]@{ Name = '门禁/空 catch';    Script = 'tools/check-silent-catch.ps1' },
    [pscustomobject]@{ Name = '门禁/成本审计';    Script = 'tools/check-cost.ps1' },
    [pscustomobject]@{ Name = '门禁/规则一致性';  Script = 'tools/check-rules.ps1' },
    [pscustomobject]@{ Name = '门禁/命名';        Script = 'tools/check-naming.ps1' },
    [pscustomobject]@{ Name = '门禁/圈复杂度';    Script = 'tools/check-complexity.ps1' },
    [pscustomobject]@{ Name = '门禁/领域方向';    Script = 'tools/check-domain-direction.ps1' },
    [pscustomobject]@{ Name = '门禁/反模式';      Script = 'tools/check-antipattern.ps1' },
    [pscustomobject]@{ Name = '门禁/PS 编码';     Script = 'tools/check-ps1-encoding.ps1' },
    [pscustomobject]@{ Name = '门禁/自检对照';    Script = 'tools/check-selftest.ps1' }
)

# =============================================================================
# 判据（集中在此，便于评审与阳性对照）
# =============================================================================

function Test-Reportable {
    # 上报触发条件：三者齐备。缺任一（本地裸跑）即跳过上报——不猜、不半上报。
    param([string]$Token, [string]$Repository, [string]$Sha)
    return (-not [string]::IsNullOrWhiteSpace($Token)) -and
           (-not [string]::IsNullOrWhiteSpace($Repository)) -and
           (-not [string]::IsNullOrWhiteSpace($Sha))
}

function Get-CheckConclusion {
    # 门禁退出码 → check run 结论。**只看退出码**：门禁脚本的判据在它自己肚子里，
    # 这里越权解读输出就等于造第二个判据（两处口径必然漂移）。
    param([int]$Rc)
    if ($Rc -eq 0) { return 'success' }
    return 'failure'
}

function Get-CheckTitle {
    param([string]$Name, [int]$Rc)
    if ($Rc -eq 0) { return "$Name 通过" }
    return "$Name 未通过（exit $Rc）"
}

function New-SummaryText {
    # 尾部截断：门禁的输出是"最后一屏最有用"（结论、计数、失败明细都在尾部），
    # 故截尾而非截头。空输出给一句占位——空 summary 在 UI 上是一个空白折叠块，看起来像坏了。
    param([string[]]$Lines, [int]$MaxChars)
    $text = (@($Lines) -join "`n").Trim()
    if ([string]::IsNullOrEmpty($text)) { return '（本道门禁无输出）' }
    if ($text.Length -le $MaxChars) { return $text }
    return "（输出过长，仅留尾部 $MaxChars 字符；完整输出见 job 日志）`n" + $text.Substring($text.Length - $MaxChars)
}

function New-CheckRunBody {
    # 单次 POST（status=completed）而非「先 in_progress 后 PATCH」：出口有秒级抖动
    # （出口有秒级抖动），少一半 API 调用，而时长仍由显式时间戳呈现。
    param(
        [string]$Name,
        [string]$Sha,
        [int]$Rc,
        [string[]]$Lines,
        [datetime]$StartedAt,
        [datetime]$CompletedAt
    )
    # .NET 自定义格式串里 'Z' 不是安全的字面量，故拼在格式串之外。
    $fmt = 'yyyy-MM-ddTHH:mm:ss'
    return @{
        name         = $Name
        head_sha     = $Sha
        status       = 'completed'
        conclusion   = (Get-CheckConclusion $Rc)
        started_at   = $StartedAt.ToUniversalTime().ToString($fmt) + 'Z'
        completed_at = $CompletedAt.ToUniversalTime().ToString($fmt) + 'Z'
        output       = @{
            title   = (Get-CheckTitle $Name $Rc)
            summary = (New-SummaryText -Lines $Lines -MaxChars $SummaryChars)
        }
    }
}

function New-AuthHeaders {
    # 抽出成纯函数以便 SelfTest 断言——"漏了 Authorization / 漏了 Api-Version"这类错在真跑时
    # 都表现为 401/400，而判据本身是纯字符串，能在不联网的阳性对照里被证伪。
    param([string]$Token)
    return @{
        Authorization          = "Bearer $Token"
        Accept                 = 'application/vnd.github+json'
        'X-GitHub-Api-Version' = '2022-11-28'
    }
}

function Publish-CheckRun {
    # 返回 $true/$false——**不抛异常**。上报是配角：调用方拿到 $false 只告警，绝不改门禁结论。
    #
    # ⚠️ **不用 gh CLI**（2026-10-10 实测踩坑）：本仓自托管池里有的节点没装 gh（DKY），
    # 走 gh 的话上报会全灭——而 fail-open 又让它只表现为一条警告（作业照样绿）。改用
    # `Invoke-RestMethod` 直连 REST：只依赖 PowerShell 本体与 GITHUB_TOKEN，节点无关。
    param([hashtable]$Body, [string]$Repository, [string]$Token)
    $json = $Body | ConvertTo-Json -Depth 6
    for ($i = 1; $i -le 3; $i++) {
        try {
            # 5.1 默认可能只协商到 TLS 1.0；显式补上 1.2（不改动其他协议位，避免误伤）。
            if ([Net.ServicePointManager]::SecurityProtocol -notmatch 'Tls12') {
                [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
            }
            # 正文按 **UTF-8 字节** 发送：check 名与 summary 都是中文，5.1 默认按 ANSI 编码会把它们变成乱码/400。
            $resp = Invoke-RestMethod -Uri "https://api.github.com/repos/$Repository/check-runs" -Method Post `
                -Headers (New-AuthHeaders $Token) `
                -ContentType 'application/json; charset=utf-8' `
                -Body ([System.Text.Encoding]::UTF8.GetBytes($json)) `
                -TimeoutSec 30
            return [bool]($resp -and $resp.id)
        } catch {
            if ($i -lt 3) { Start-Sleep -Seconds (2 * $i); continue }
            Write-Host "    上报异常（不判死）：$($_.Exception.Message)"
            return $false
        }
    }
    return $false
}

function Invoke-Gate {
    # 跑一道门禁并采集输出。返回 @{ Rc; Lines }。
    # 采集走 `6>&1 2>&1`：5.1 起 Write-Host 写的是 6 号信息流，不重定向就**拿不到**
    # （门禁脚本全靠 Write-Host 输出，这是旧实现"日志有、变量里没有"的分水岭）。
    # 调用期间局部降 $ErrorActionPreference 为 Continue：5.1 下 `2>&1` 会把原生 stderr
    # 包成 ErrorRecord，叠加脚本头 Stop 即成终止性错误（与 gh-invoke.ps1 头注释同款的坑）。
    param([string]$Name, [string]$Path)

    if (-not (Test-Path $Path)) {
        $msg = "::error::$Name 对应的脚本不存在：$Path —— 清单与实际脚本不符（脚本改名后漏改上方清单即此形态）"
        Write-Host $msg
        return [pscustomobject]@{ Rc = 2; Lines = @($msg) }
    }

    $lines = New-Object System.Collections.Generic.List[string]
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $global:LASTEXITCODE = 0
        & $Path 6>&1 2>&1 | ForEach-Object {
            $s = "$_"
            $lines.Add($s)
            Write-Host $s          # 同时落到 job 日志：summary 是摘要，日志才是证据
        }
        $rc = $global:LASTEXITCODE
        if ($null -eq $rc) { $rc = 0 }
    } finally {
        $ErrorActionPreference = $prevEap
    }
    return [pscustomobject]@{ Rc = [int]$rc; Lines = $lines.ToArray() }
}

# =============================================================================
# 阳性对照
# =============================================================================
if ($SelfTest) {
    Write-Host '=== 阳性对照（每条规则各必须变红，合法样例必须无误报）==='
    $bad = 0
    function Assert-Ok([string]$Name, [bool]$Ok) {
        if ($Ok) {
            Write-Host ("  [绿] {0}" -f $Name) -ForegroundColor Green
        } else {
            Write-Host ("  [漏] {0}" -f $Name) -ForegroundColor Red
            $script:bad++
        }
    }

    # --- 结论映射：只看退出码 ---
    Assert-Ok '退出码 0 → success' ((Get-CheckConclusion 0) -eq 'success')
    Assert-Ok '退出码 1 → failure' ((Get-CheckConclusion 1) -eq 'failure')
    Assert-Ok '退出码 2 → failure（不存在/入参错同样不许判绿）' ((Get-CheckConclusion 2) -eq 'failure')

    # --- 标题 ---
    Assert-Ok '通过标题含「通过」' ((Get-CheckTitle '门禁/i18n' 0) -match '通过')
    Assert-Ok '未通过标题含「未通过 exit N」' ((Get-CheckTitle '门禁/i18n' 3) -match '未通过.*exit 3')

    # --- summary 截断：合法短文本不得被动、超限必须留尾部而非头部 ---
    $short = 'abc' + 'def'
    Assert-Ok 'summary 短文本原样保留' ((New-SummaryText -Lines @($short) -MaxChars 100) -eq $short)
    $long = 'HEAD-MARKER' + ('x' * 200) + 'TAIL-MARKER'
    $cut = New-SummaryText -Lines @($long) -MaxChars 50
    Assert-Ok 'summary 超限截尾（保留尾部）' ($cut.EndsWith('TAIL-MARKER'))
    Assert-Ok 'summary 超限截尾（弃掉头部）' (-not $cut.Contains('HEAD-MARKER'))
    Assert-Ok 'summary 空输出给占位而非空串' ((New-SummaryText -Lines @() -MaxChars 50) -ne '')
    # 多行也要成串（旧实现只取第一行是典型半吊子）
    Assert-Ok 'summary 多行合并' ((New-SummaryText -Lines @('l1', 'l2') -MaxChars 100) -eq "l1`nl2")

    # --- body 结构：POST 的 JSON 缺字段时 GitHub 回 422，故逐字段断言 ---
    $t0 = Get-Date '2026-10-10T10:00:00Z'
    $t1 = Get-Date '2026-10-10T10:00:07Z'
    $body = New-CheckRunBody -Name '门禁/注册表' -Sha 'deadbeef' -Rc 1 -Lines @('boom') -StartedAt $t0 -CompletedAt $t1
    $json = $body | ConvertTo-Json -Depth 6 | ConvertFrom-Json
    Assert-Ok 'body.name 透传' ($json.name -eq '门禁/注册表')
    Assert-Ok 'body.head_sha 透传' ($json.head_sha -eq 'deadbeef')
    Assert-Ok 'body.status = completed' ($json.status -eq 'completed')
    Assert-Ok 'body.conclusion 由退出码派生' ($json.conclusion -eq 'failure')
    Assert-Ok 'body.output.title 存在' ($json.output.title -eq '门禁/注册表 未通过（exit 1）')
    Assert-Ok 'body.output.summary 存在' ($json.output.summary -eq 'boom')
    # 时间戳断言看**序列化后的原文**而不是 ConvertFrom-Json 的结果：后者会把 ISO8601 形式
    # 的字符串还原成 [DateTime]，再 -match 就是拿当前区域格式（2026/10/10 …）去比，必假绿。
    $rawJson = $body | ConvertTo-Json -Depth 6
    Assert-Ok 'body.started_at 为 ISO8601 UTC（看原文）' ($rawJson -match '"started_at":\s*"2026-10-10T10:00:00Z"')
    Assert-Ok 'body.completed_at 为 ISO8601 UTC（看原文）' ($rawJson -match '"completed_at":\s*"2026-10-10T10:00:07Z"')
    # 中文经 ConvertTo-Json 往返不得丢
    Assert-Ok '中文 check 名往返不丢' ((($body | ConvertTo-Json -Depth 6 | ConvertFrom-Json).output.title) -match '未通过')

    # --- 上报触发条件：三者缺任一即不报（本地裸跑不得误发 check） ---
    Assert-Ok '三者齐备才上报' (Test-Reportable -Token 't' -Repository 'o/r' -Sha 's')
    Assert-Ok '缺 token 不上报' (-not (Test-Reportable -Token '' -Repository 'o/r' -Sha 's'))
    Assert-Ok '缺 repo 不上报' (-not (Test-Reportable -Token 't' -Repository '' -Sha 's'))
    Assert-Ok '缺 sha 不上报' (-not (Test-Reportable -Token 't' -Repository 'o/r' -Sha ''))
    Assert-Ok '空串不算齐备（空白 token）' (-not (Test-Reportable -Token '   ' -Repository 'o/r' -Sha 's'))

    # --- 上报请求头（2026-10-10 换成 REST 直连后新增）：漏 Authorization → 401、漏 Api-Version → 400，
    #     两类都在真跑时只表现为"一条警告"，所以在不联网的阳性对照里先钉住。 ---
    $h = New-AuthHeaders -Token 'ghs_demo'
    Assert-Ok '头部含 Bearer 授权' ($h.Authorization -eq 'Bearer ghs_demo')
    Assert-Ok '头部声明 Api-Version' ($h['X-GitHub-Api-Version'] -eq '2022-11-28')
    Assert-Ok '头部 Accept 为 github+json' ($h.Accept -eq 'application/vnd.github+json')
    # 依赖 gh CLI 的写法必须彻底消失：池内有节点没装 gh（DUSK/DKY 那台），走 gh 会全灭且只留一条警告。
    # 注意正则要**拆开拼**：它自己就写在被扫的这个文件里，整体字面量会匹配到自己（第一版就这么假红）。
    $src = Get-Content -Raw $PSCommandPath
    $ghPattern = 'Invoke-' + ('Gh' + '\s') + '|gh ' + 'api '
    Assert-Ok '脚本不再依赖 gh CLI' (-not ($src -match $ghPattern))

    # --- 清单：改名漏登记必须在这里现形（否则要等 CI 上红才知道） ---
    $missing = @($GateCatalog | Where-Object { -not (Test-Path (Join-Path $Root $_.Script)) })
    Assert-Ok ("清单全部脚本均存在（缺 {0} 道）" -f $missing.Count) ($missing.Count -eq 0)
    Assert-Ok '清单 check 名唯一' (@($GateCatalog.Name | Sort-Object -Unique).Count -eq $GateCatalog.Count)
    $badNames = @($GateCatalog | Where-Object { $_.Name -notmatch '^门禁/' })
    Assert-Ok '清单 check 名统一「门禁/」前缀' ($badNames.Count -eq 0)
    Assert-Ok '清单非空' ($GateCatalog.Count -gt 0)

    # --- 执行采集：Write-Host 必须进得了 summary（这一条是本次机制的命门） ---
    $fxDir = Join-Path ([System.IO.Path]::GetTempPath()) ("run-gates-fixture-{0}" -f [guid]::NewGuid().ToString('N'))
    [void](New-Item -ItemType Directory -Path $fxDir -Force)
    try {
        $fxFail = Join-Path $fxDir 'fail.ps1'
        [System.IO.File]::WriteAllText($fxFail, "Write-Host 'probe-line'`nWrite-Host ':error::boom'`nexit 3`n", (New-Object System.Text.UTF8Encoding($false)))
        $r1 = Invoke-Gate -Name '门禁/probe' -Path $fxFail
        Assert-Ok '采集：退出码透传（3）' ($r1.Rc -eq 3)
        Assert-Ok '采集：Write-Host 输出进 Lines' (@($r1.Lines) -contains 'probe-line')
        Assert-Ok '采集：:error:: 注解行进 Lines' (@($r1.Lines) -contains ':error::boom')

        $fxOk = Join-Path $fxDir 'ok.ps1'
        [System.IO.File]::WriteAllText($fxOk, "Write-Host 'all good'`nexit 0`n", (New-Object System.Text.UTF8Encoding($false)))
        $r2 = Invoke-Gate -Name '门禁/probe' -Path $fxOk
        Assert-Ok '采集：退出码 0 → Rc 0' ($r2.Rc -eq 0)

        # 清单漂移形态：脚本不存在必须显式红灯（不能静默算过）
        $r3 = Invoke-Gate -Name '门禁/不存在' -Path (Join-Path $fxDir 'nope.ps1')
        Assert-Ok '采集：脚本不存在 → 非零退出码' ($r3.Rc -ne 0)
        Assert-Ok '采集：脚本不存在 → Lines 有 ::error::' (@(@($r3.Lines) -match '::error::').Count -gt 0)
    } finally {
        Remove-Item $fxDir -Recurse -Force -ErrorAction SilentlyContinue
    }

    Write-Host ''
    if ($bad -gt 0) {
        Write-Host ("阳性对照失败：{0} 条未通过" -f $bad) -ForegroundColor Red
        exit 1
    }
    Write-Host '阳性对照全部通过' -ForegroundColor Green
    exit 0
}

# =============================================================================
# 主流程
# =============================================================================
$repo = if ([string]::IsNullOrWhiteSpace($Repo)) { $env:GITHUB_REPOSITORY } else { $Repo }
$sha = if ([string]::IsNullOrWhiteSpace($HeadSha)) { $env:GITHUB_SHA } else { $HeadSha }
$reporting = Test-Reportable -Token $env:GH_TOKEN -Repository $repo -Sha $sha

Write-Host ("=== 门禁 {0} 道（逐道上报为 PR check：{1}）===" -f $GateCatalog.Count, $(if ($reporting) { "是 → $repo @ $sha" } else { '否（缺 GH_TOKEN/GITHUB_REPOSITORY/GITHUB_SHA，本地裸跑）' }))

Push-Location $Root
$failed = New-Object System.Collections.Generic.List[string]
# 上报的熔断器：首个上报失败即放弃后续上报（Publish-CheckRun 自身已带 3 次退避重试，走到失败不是瞬态，
# 再试 9 道只是白等 9×6s 并刷 9 条同样的告警）。门禁结论完全不受它影响。
$reportGivenUp = $false
# 上报计数：上报失败只告警 ⇒ 作业照样能绿，于是"机制静默失效"与"机制正常"外观相同。
# 结尾那行 `已上报 N/M` 就是给这个盲区留的判据——9/10 与 10/10 在日志里一眼可分。
$reported = 0
try {
    foreach ($g in $GateCatalog) {
        $path = Join-Path $Root $g.Script
        Write-Host "::group::$($g.Script)"
        $startedAt = Get-Date
        $r = Invoke-Gate -Name $g.Name -Path $path
        $completedAt = Get-Date
        Write-Host '::endgroup::'

        if ($r.Rc -ne 0) {
            Write-Host "::error::$($g.Script) 未通过（exit $($r.Rc)）"
            $failed.Add("$($g.Name)（exit $($r.Rc)）")
        } else {
            Write-Host "  $($g.Script) 通过"
        }

        if ($reporting -and -not $reportGivenUp) {
            $body = New-CheckRunBody -Name $g.Name -Sha $sha -Rc $r.Rc -Lines $r.Lines -StartedAt $startedAt -CompletedAt $completedAt
            if (Publish-CheckRun -Body $body -Repository $repo -Token $env:GH_TOKEN) {
                $reported++
                Write-Host "  已上报 check：$($g.Name)"
            } else {
                $reportGivenUp = $true
                Write-Host "::warning::$($g.Name) 上报失败——后续门禁不再尝试上报；门禁结论不受影响（上报是配角）"
            }
        }
    }
} finally {
    Pop-Location
}

Write-Host ''
# 上报结果行（判据，不只是日志）：只在真去上报时打印。上报中途熔断会以 ::warning:: 显形——
# 缺的那几条 check 与"门禁本来就少一道"外观相同，所以这个数必须写出来。
if ($reporting) {
    if ($reportGivenUp) {
        Write-Host ("::warning::check 上报中断：已上报 {0}/{1} 条——PR 的 Checks 列表会缺条目，请查 gh/权限/出口（门禁结论不受影响）" -f $reported, $GateCatalog.Count)
    } else {
        Write-Host ("已逐道上报 check {0}/{1} 条" -f $reported, $GateCatalog.Count)
    }
}
if ($failed.Count -gt 0) {
    Write-Host ("门禁失败 {0} 道：{1}" -f $failed.Count, ($failed -join ' / '))
    exit 1
}
Write-Host ("全部 {0} 道门禁通过" -f $GateCatalog.Count)
exit 0
