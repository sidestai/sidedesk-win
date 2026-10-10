# =============================================================================
# audit-flywheel.ps1 — 飞轮健康审计（[FLY-5] 周期层）
# 检查飞轮各环节的健康度，发现缺口输出报告；供 CI 周期任务或手动执行。
# 输出：控制台报告 + 建议创建的 issue 清单
# 退出码：0=健康 / 1=有缺口（不阻断 CI，仅报告——缺口由人或定时任务转 issue）
# =============================================================================
param(
    # #537：weekly.yml 传 -CreateIssue，但本脚本 param() 一直没有该开关（2026-09-22 合并丢参），
    # 传参即报「找不到参数」→ 自动建 issue 路径静默失效。补回并实现。
    [switch]$CreateIssue
)

$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$Repo = if ($env:GITHUB_REPOSITORY) { $env:GITHUB_REPOSITORY } else { 'gozhhu/sidedesk-win' }

$findings = New-Object System.Collections.Generic.List[string]
$suggestions = New-Object System.Collections.Generic.List[string]

function Read-Utf8([string]$path) { [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) }

# ---------------------------------------------------------------------------
Write-Host "=== [A] 磁盘一致性（复用现有门禁） ==="
$regResult = & powershell -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'check-registry.ps1') 2>&1
$i18nResult = & powershell -ExecutionPolicy Bypass -File (Join-Path $Root 'tools\i18n\check-i18n.ps1') 2>&1
$regErr = ($regResult | Select-String 'ERROR: (\d+)').Matches[0].Groups[1].Value
$i18nErr = ($i18nResult | Select-String 'ERROR: (\d+)').Matches[0].Groups[1].Value
Write-Host "    registry ERROR=$regErr / i18n ERROR=$i18nErr"
if ([int]$regErr -gt 0) { $findings.Add("注册表门禁有 $regErr 个 ERROR（main 分支上不应存在）") }
if ([int]$i18nErr -gt 0) { $findings.Add("i18n 门禁有 $i18nErr 个 ERROR（main 分支上不应存在）") }

# ---------------------------------------------------------------------------
Write-Host "=== [B] GitHub 内容健康 ==="
if (Get-Command gh -ErrorAction SilentlyContinue) {
    # B1: open issue 无里程碑
    $noMilestone = @(gh issue list -R $Repo --state open --json number,milestone -q '.[] | select(.milestone == null) | .number' 2>$null)
    if ($noMilestone.Count -gt 0) {
        $findings.Add("$($noMilestone.Count) 个 open issue 无里程碑归属（#$( $noMilestone -join ', #' )）")
        $suggestions.Add("为上述 issue 归入里程碑或创建新里程碑")
    }

    # B2: open issue 无标签
    $noLabel = @(gh issue list -R $Repo --state open --json number,labels -q '.[] | select((.labels | length) == 0) | .number' 2>$null)
    if ($noLabel.Count -gt 0) {
        $findings.Add("$($noLabel.Count) 个 open issue 无标签（#$( $noLabel -join ', #' )）")
        $suggestions.Add("为上述 issue 打标签（P0-P3 / bug / enhancement）")
    }

    # B3: 里程碑完结但无回顾 issue（标题前缀精确匹配，不走全文搜索——全文会误匹配提到"回顾"的其他 issue）
    # 实现注意：PS 5.1 调 gh 会剥掉 jq 里的双引号（"open"→open→function not found），故 JSON 过滤一律走 ConvertFrom-Json
    $msAll = @(gh api repos/$Repo/milestones 2>$null | ConvertFrom-Json)
    $milestones = @($msAll | Where-Object { $_.open_issues -eq 0 -and $_.state -eq 'open' } | ForEach-Object { $_.title })
    $retroTitles = @(gh issue list -R $Repo --state all --limit 200 --json title 2>$null | ConvertFrom-Json |
        ForEach-Object { $_.title } | Where-Object { $_ -match '^回顾[:：]' })
    foreach ($ms in $milestones) {
        $msPattern = [regex]::Escape($ms)
        $hasRetro = @($retroTitles | Where-Object { $_ -match "^回顾[:：]\s*$msPattern" }).Count
        if ($hasRetro -eq 0) {
            $findings.Add("里程碑「$ms」已完结但无回顾 issue")
            $suggestions.Add("创建回顾 issue：$ms 什么靠人肉？什么该升为门禁？")
        }
    }

    # B4: open PR 超 7 天
    $oldPRs = @(gh pr list -R $Repo --state open --json number,createdAt --jq '.[] | select(.createdAt < (now - 7*24*3600*1000)) | .number' 2>$null)
    if ($oldPRs.Count -gt 0) {
        $findings.Add("$($oldPRs.Count) 个 open PR 超过 7 天未合并（#$($oldPRs -join ', #')）——PR 应小而短命")
        $suggestions.Add("催审或拆分为小 PR")
    }

    # B5: Environments 是否已建
    $envs = @(gh api repos/$Repo/environments --jq '.environments[].name' 2>$null)
    if ($envs -notcontains 'staging' -or $envs -notcontains 'production') {
        $findings.Add("GitHub Environments staging/production 未创建——release.yml 审批门仍为注释态")
        $suggestions.Add("管理员在 settings → Environments 创建 staging 和 production")
    }

    # B6: open PR 存在失败/未完成 check（CI 红灯无消费——2026-09-21 复盘：#53/#55 红 9 小时无感知，
    #     门禁全部正常工作，断的是"红灯 → 人的注意力"这段信号链）
    $openPRs = @(gh pr list -R $Repo --state open --json number --jq '.[].number' 2>$null)
    foreach ($n in $openPRs) {
        $checksOut = gh pr checks $n --repo $Repo 2>&1
        if ($LASTEXITCODE -ne 0 -and "$checksOut" -notmatch 'no checks') {
            $findings.Add("PR #$n 存在失败/未完成的 CI check——红灯须当天消费（修复/重跑/明确记录原因），红链上不叠新 PR")
            $suggestions.Add("查看 PR #$n 的 checks 并处理（gh pr checks $n）")
        }
    }
    # B7: stale PR（开放但超 14 天无更新——审查队列积压信号）
    $stalePrs = @(gh pr list -R $Repo --state open --json number,updatedAt -q '.[] | select((now - (.updatedAt | fromdateiso8601)) > 1209600) | .number' 2>$null)
    if ($stalePrs.Count -gt 0) {
        $findings.Add("$($stalePrs.Count) 个 PR 开放超 14 天未更新（#$($stalePrs -join ', #')）——审查队列积压，考虑批量处理")
    }

    # B8: 分支生命周期（已合并未删 / 无开放 PR 挂靠的孤儿）
    # 远端被删后本地副本仍留着是常态（ls-remote 看不见），故远端 + 本地双扫；参照系 origin/dev
    $mergedHeads = @{}
    foreach ($pr in @(gh pr list -R $Repo --state merged --json headRefName -q '.[].headRefName' 2>$null | Select-Object -First 30)) {
        $mergedHeads[$pr] = $true
    }
    $openHeads = @{}
    foreach ($pr in @(gh pr list -R $Repo --state open --json headRefName -q '.[].headRefName' 2>$null)) {
        $openHeads[$pr] = $true
    }
    $protected = @('main', 'dev', 'public')  # public 为历史开源镜像分支（repo-to-public.yml 已回收，#418），去留归 owner（见 workflow.md 工作流生命周期节）
    $staleBranches = @(); $orphanBranches = @()
    $remoteBranches = @(git ls-remote --heads origin 2>$null | ForEach-Object { ($_ -split 'refs/heads/')[1] })
    $localBranches = @(git branch --format '%(refname:short)' 2>$null)
    $localMerged = @(git branch --merged origin/dev --format '%(refname:short)' 2>$null)
    foreach ($br in ($remoteBranches + $localBranches | Select-Object -Unique)) {
        if ($br -in $protected) { continue }
        $isMerged = $mergedHeads.ContainsKey($br) -or ($localMerged -contains $br)
        if ($isMerged) { $staleBranches += $br; continue }
        if (-not $openHeads.ContainsKey($br)) { $orphanBranches += $br }
    }
    if ($staleBranches.Count -gt 0) {
        $findings.Add("$($staleBranches.Count) 个已合并未删分支（$($staleBranches -join ', ')）——零风险清理；owner 开 Automatically delete head branches 一劳永逸")
    }
    if ($orphanBranches.Count -gt 0) {
        $findings.Add("$($orphanBranches.Count) 个无 PR 挂靠的孤儿分支（$($orphanBranches -join ', ')）——要么补 PR 要么删除")
    }

    # B9: 语言规范——issue/PR 标题必须中文（conventions.md 语言规范；#38 英文标题教训）
    # 同 B3：jq 字符串字面量在 PS 5.1 下被剥引号，改 ConvertFrom-Json
    $badTitles = @()
    foreach ($t in @(gh issue list -R $Repo --state all --limit 20 --json number,title 2>$null | ConvertFrom-Json |
        ForEach-Object { "#$($_.number) $($_.title)" })) {
        if ($t -notmatch '[一-鿿]') { $badTitles += $t }
    }
    # PR 排除 bot 作者（Dependabot 自动 PR 标题英文且不可控，不在规范范围）
    foreach ($t in @(gh pr list -R $Repo --state all --limit 20 --json number,title,author 2>$null | ConvertFrom-Json |
        Where-Object { $_.author.login -ne 'dependabot[bot]' } |
        ForEach-Object { "PR#$($_.number) $($_.title)" })) {
        if ($t -notmatch '[一-鿿]') { $badTitles += $t }
    }
    if ($badTitles.Count -gt 0) {
        $findings.Add("$($badTitles.Count) 个 issue/PR 标题无中文（$($badTitles -join '；')）——仓库协作内容必须中文（conventions.md 语言规范）")
    }

    # B10: 飞轮断链——open issue 超 7 天且无任何 PR 正文引用（僵尸候选）
    $referenced = @{}
    foreach ($prBody in @(gh pr list -R $Repo --state all --json body -q '.[].body' 2>$null)) {
        foreach ($m in [regex]::Matches(($prBody -join ' '), '#(\d+)')) { $referenced[[int]$m.Groups[1].Value] = $true }
    }
    $zombieIssues = @()
    foreach ($iss in @(gh issue list -R $Repo --state open --json number,createdAt -q '.[] | select((now - (.createdAt | fromdateiso8601)) > 604800) | .number' 2>$null)) {
        if (-not $referenced.ContainsKey([int]$iss)) { $zombieIssues += $iss }
    }
    if ($zombieIssues.Count -gt 0) {
        $findings.Add("$($zombieIssues.Count) 个 open issue 超 7 天无任何 PR 引用（#$($zombieIssues -join ', #')）——deferred 的打标签声明，其余该排期")
    }

    # B11: 合并顺序纪律——「CI 必须**跑完**再合并」（2026-09-24 定规，workflow.md 合并前置条件）
    #
    # 判据不是"合并后 checks 是不是绿的"（那个 GitHub 会自己复算），而是**合并那一刻
    # checks 有没有跑完**：把每个 check 的 startedAt/completedAt 与 PR 的 mergedAt 比。
    #
    #   startedAt < mergedAt 且 completedAt > mergedAt  → 合并时它还在跑 = 违规
    #   startedAt >= mergedAt                            → 合并后才触发的（如
    #                                                      「PR 清零通知」），不算违规
    #   最新一次结论是失败类且 startedAt < mergedAt       → 带红灯合并 = 违规
    #   一条 startedAt < mergedAt 的都没有                → 没有 CI 记录就合并了
    #
    # ⚠️ **同名 check 只算最后一次**：ci.yml 有 `cancel-in-progress: true`，同一分支
    # 连推两次会把前一次的 run 置为 CANCELLED。不按名字归并的话，每个被顶掉的旧 run
    # 都会被判成"带红灯合并"——那是纯假阳性（本机对 37 个已合并 PR 实测过：#128 就是
    # 这样被误报的，最新一次三个 check 全 SUCCESS）。
    $mergedPRs = @()
    $mergedRaw = gh pr list -R $Repo --state merged --limit 50 --json number,mergedAt,statusCheckRollup 2>$null
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($mergedRaw)) {
        # 审计自身也要有注入验证：取不到数据必须**报出来**，不能静默跳过（曾两例静默失效）
        $findings.Add("B11 取已合并 PR 失败（gh pr list --state merged 无输出）——合并顺序审计本次未生效")
    } else {
        try {
            $parsed = $mergedRaw | ConvertFrom-Json
            # ConvertFrom-Json 对「JSON 数组」的管道展开行为在不同宿主/版本下不一致（实测同一语句：
            # 交互进程平铺为 50 个 PR，-File 子进程包成 1 个嵌套数组）——强制解包到 PSCustomObject 层，
            # 否则下面 foreach 里 $pr.mergedAt 是对数组成员枚举，[datetime] 转换全军覆没
            while ($parsed -is [System.Array] -and @($parsed).Count -gt 0 -and @($parsed)[0] -isnot [System.Management.Automation.PSCustomObject]) {
                $parsed = @($parsed)[0]
            }
            $mergedPRs = @($parsed)
        } catch {
            $findings.Add("B11 解析已合并 PR 失败：$($_.Exception.Message)——合并顺序审计本次未生效")
        }
    }
    # 窗口取 7 天：审计每周一跑一次，每起违规正好浮出来一次；再放宽只会把同一批
    # 历史违规反复报，把其它检查项挤出报告。
    $since = (Get-Date).ToUniversalTime().AddDays(-7)
    $redMerged = @(); $halfBaked = @(); $noCI = @(); $billingMerged = @()
    foreach ($pr in $mergedPRs) {
      try {
        $at = [datetime]$pr.mergedAt
        if ($at -lt $since) { continue }
        $pre = @($pr.statusCheckRollup | Where-Object { $_.startedAt -and ([datetime]$_.startedAt) -lt $at })
        if ($pre.Count -eq 0) { $noCI += "#$($pr.number)"; continue }
        # 同名（同 workflow + 同 name）只留最后一次，理由见上面的 cancel-in-progress 说明
        $latest = @($pre | Group-Object { "$($_.workflowName)/$($_.name)" } | ForEach-Object {
            $_.Group | Sort-Object { [datetime]$_.startedAt } | Select-Object -Last 1
        })
        $still = @($latest | Where-Object { -not $_.completedAt -or ([datetime]$_.completedAt) -gt $at })
        if ($still.Count -gt 0) {
            $halfBaked += "#$($pr.number)（$(($still | ForEach-Object { $_.name }) -join '/')）"
        }
        $failed = @($latest | Where-Object { $_.conclusion -in @('FAILURE', 'TIMED_OUT', 'ACTION_REQUIRED', 'STARTUP_FAILURE', 'STALE') })
        if ($failed.Count -gt 0) {
            # 区分「真红灯」与「计费假红」：计费故障时 job 从未启动（0 步、瞬败），
            # 真实构建/测试失败至少执行了多个 step、耗时数十秒到数分钟。
            # 耗时 <30s 做初筛（排队延迟可达 ~20s），再用 steps=0 确认（避免启发式误判）。
            $envFail = @(); $realFail = @()
            foreach ($f in $failed) {
                $dur = ([datetime]$f.completedAt) - ([datetime]$f.startedAt)
                if ($dur.TotalSeconds -lt 30) { $envFail += $f } else { $realFail += $f }
            }
            $isBilling = $false
            if ($envFail.Count -gt 0 -and $realFail.Count -eq 0) {
                $jobId = ([regex]::Match(($envFail[0].detailsUrl -as [string]), '/job/(\d+)')).Groups[1].Value
                if ($jobId) {
                    $stepCount = (gh api repos/$Repo/actions/jobs/$jobId --jq '.steps | length' 2>$null | Out-String).Trim()
                    if ($stepCount -eq '0') { $isBilling = $true }
                } else {
                    $isBilling = $true  # 取不到 job ID 时按耗时启发式归类
                }
            }
            if ($isBilling) {
                $billingMerged += "#$($pr.number)（$(($envFail | ForEach-Object { $_.name }) -join '/')）"
            } else {
                $redMerged += "#$($pr.number)（$(($failed | ForEach-Object { "$($_.name):$($_.conclusion)" }) -join '/')）"
            }
        }
      } catch {
        # 单条脏数据（实测：合并落库瞬间 statusCheckRollup 处于竞态中间态，字段偶发被数组包装）
        # 不许崩掉整段审计，但也不许静默——记入 findings 让下次重跑确认（与「取不到数据必须报出」同则）
        $findings.Add("B11 PR #$($pr.number) check 数据异常（$($_.Exception.Message)）——疑似 gh 竞态脏数据，请重跑审计确认")
      }
    }
    # 按类聚合而不是一个 PR 一条：一次审计掉出二十条同质 finding 会把报告淹掉，
    # 而它们要的动作是同一个（改合并习惯 + 上分支保护）。
    if ($billingMerged.Count -gt 0) {
        $findings.Add("$($billingMerged.Count) 个 PR 因 CI 计费故障导致假红合并（$($billingMerged -join '，')）——job 从未启动（0 步/瞬败），非真实红灯；先修复计费再谈合并纪律")
        $suggestions.Add("管理员在 GitHub Settings → Billing & plans 修复付款后重跑失败 workflow；在此之前 B11 红灯/未跑完统计含此环境性噪声")
    }
    if ($redMerged.Count -gt 0) {
        $findings.Add("$($redMerged.Count) 个 PR 带着红灯合并（$($redMerged -join '，')）——红灯先消费（修复/重跑/记录原因），不得合并")
    }
    if ($halfBaked.Count -gt 0) {
        $findings.Add("$($halfBaked.Count) 个 PR 在 CI 未跑完时就合并（$($halfBaked -join '，')）——合并前必须等 checks 全部完成且 ✅")
        $suggestions.Add("合并前先 gh pr checks <N> --watch 等绿；根治靠分支保护（见 workflow.md 合并前置条件）")
    }
    if ($noCI.Count -gt 0) {
        $findings.Add("$($noCI.Count) 个 PR 一条 CI 记录都没有就合并了（$($noCI -join '，')）——合并前必须有 CI 记录")
    }

    # B12: 已合入 dev 但 issue 仍未关（#109 的机制兜底）
    # 自动闭环（issue-close-on-dev-merge.yml）在合并那一刻就跑；这里做的是**事后对账**：
    # workflow 被禁用、token 权限不足、脚本报错、历史人工漏关——四种都会表现为
    # "dev 里已有 fixes #N，issue 还开着"。只认关闭关键字（不认「关联 #N」），与 check-pr.ps1 同界。
    # 窗口取最近 30 个已合并 dev PR（不按天数：dev 合并密度低，7 天窗口可能为空）。
    $devMergedRaw = gh pr list -R $Repo --base dev --state merged --limit 30 --json number,body,commits 2>$null
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($devMergedRaw)) {
        $findings.Add("B12 取已合并 dev PR 失败（gh pr list --base dev 无输出）——issue 闭环对账本次未生效")
    } else {
        $kw = '(?i)(?:fixes|closes|resolves)\s+#(\d+)'
        $claimed = @{}
        foreach ($pr in ($devMergedRaw | ConvertFrom-Json)) {
            $t = "$($pr.body)"
            foreach ($c in $pr.commits) { $t += "`n" + $c.messageHeadline }
            foreach ($m in [regex]::Matches($t, $kw)) {
                $n = [int]$m.Groups[1].Value
                if (-not $claimed.ContainsKey($n)) { $claimed[$n] = "#$($pr.number)" }
            }
        }
        $stillOpen = @()
        foreach ($n in ($claimed.Keys | Sort-Object)) {
            $st = (gh issue view $n -R $Repo --json state -q '.state' 2>$null | Out-String).Trim()
            if ($st -eq 'OPEN') { $stillOpen += "#$n（$($claimed[$n]) 声明关闭）" }
        }
        if ($stillOpen.Count -gt 0) {
            $findings.Add("$($stillOpen.Count) 个 issue 的工作已合入 dev 却仍开着：$($stillOpen -join '，')——自动闭环没生效或历史漏关")
            $suggestions.Add("核对后补关；若自动闭环本应生效而未生效，先查 issue-close-on-dev-merge.yml 的运行历史与 issues:write 权限")
        } else {
            Write-Host "    B12: 已合并 dev PR 声明的 issue 均已关闭"
        }
    }

    # B13: AI 协作声明——新建 issue 正文必须写明「模型 / AI 工具」（conventions.md AI 协作声明节，2026-10-09 立）
    #
    # 存量豁免：只查规则生效日之后创建的 issue（搜索限定 created:>=），生效日之前的不追认——
    # 否则上线当天三十多条历史 issue 全变 finding，真信号会被噪声淹掉。
    # 判据是"两个字段名都在"（模型/工具，中英文冒号都收），不解析值：值写「无」也算过。
    $aiSince = '2026-10-09'
    $rawNew = gh issue list -R $Repo --state open --search "created:>=$aiSince" --limit 100 --json number,body 2>$null
    if ($LASTEXITCODE -ne 0) {
        # 同 B11/B12：取不到数据必须报出来，不能静默跳过
        $findings.Add("B13 取新建 issue 失败（gh issue list --search created:>= 无输出）——AI 协作声明审计本次未生效")
    } else {
        $newIssues = @()
        if (-not [string]::IsNullOrWhiteSpace($rawNew)) { $newIssues = @($rawNew | ConvertFrom-Json) }
        $noDecl = @()
        foreach ($iss in $newIssues) {
            $body = [string]$iss.body
            if ($body -match '(模型|Model)\s*[:：]' -and $body -match '(工具|Tool)\s*[:：]') { continue }
            $noDecl += "#$($iss.number)"
        }
        if ($noDecl.Count -gt 0) {
            $findings.Add("$($noDecl.Count) 个新建 issue 缺「模型 / AI 工具」声明（$($noDecl -join ', ')）——issue 是缺口归因入口（conventions.md AI 协作声明节）")
            $suggestions.Add("按模板补「## AI 协作声明」节：- 模型：… / - AI 工具：…（纯人工编写填「无」）")
        } else {
            Write-Host "    B13: 生效日（$aiSince）后新建的 issue 均已声明模型与 AI 工具"
        }
    }

    # B14: 标签漂移——仓库出现清单外的标签，或清单本身已不可解析（#582）
    # 为什么只报「清单外」这一类：缺失与颜色/描述漂移由 weekly.yml 的 labels 作业 -Apply
    # 自动收敛（报了也会在同一轮里被修掉，纯噪声）；而"仓库里多出一个没人登记的标签"
    # 没人能自动决定该登记还是该删——删标签会从所有 issue/PR 上消失，属不可逆动作，
    # 必须人看一眼。
    # 判据只写一份：向 tools/sync-labels.ps1 要 -Json（自己再写一份比对 = 判据漂移的起点）。
    $syncLabels = Join-Path $Root 'tools\sync-labels.ps1'
    if (-not (Test-Path $syncLabels)) {
        $findings.Add('B14 缺少 tools/sync-labels.ps1——标签没有事实源，漂移无人对账')
    } else {
        $jsonOut = ''
        try { $jsonOut = (@(& $syncLabels -Check -Json 2>$null) -join "`n") } catch { $jsonOut = '' }
        $labelData = $null
        if (-not [string]::IsNullOrWhiteSpace($jsonOut)) {
            try { $labelData = $jsonOut | ConvertFrom-Json } catch { $labelData = $null }
        }
        if ($null -eq $labelData) {
            $findings.Add("B14 标签对账未生效（sync-labels.ps1 -Check -Json 无可用 JSON 输出）——先查 .github/labels.json 是否可解析")
        } elseif ("$($labelData.error)" -eq 'manifest') {
            $findings.Add("B14 标签清单自身不合规（$(@($labelData.problems) -join '；')）——坏清单不外溢，先修 .github/labels.json")
            $suggestions.Add('本地复现：pwsh tools/sync-labels.ps1 -SelfTest；修好后 -Apply 收敛')
        } elseif (@($labelData.extra).Count -gt 0) {
            $findings.Add("B14 仓库有 $(@($labelData.extra).Count) 条清单外标签（$(@($labelData.extra) -join '、')）——登记进 .github/labels.json 或删除（删标签会从所有 issue/PR 上消失，不可逆）")
            $suggestions.Add('决定后同步：pwsh tools/sync-labels.ps1 -Apply（只补不删；删除须手工）')
        } else {
            Write-Host "    B14: 仓库标签均在清单内（清单 $($labelData.manifestCount) 条 / 仓库 $($labelData.actualCount) 条）"
        }
    }

} else {
    Write-Host "    gh CLI 不可用，跳过 GitHub 内容检查"
}

# ---------------------------------------------------------------------------
Write-Host "=== [C] 飞轮规则完备性 ==="
# C1: workflow.md 是否有规则但没有对应 CI 检查
$rules = @(
    @{ DocRule = 'PR 正文必含 fixes/closes'; CICheck = 'check-pr.ps1 [1]'; ScriptExists = (Test-Path (Join-Path $Root 'tools\check-pr.ps1')) },
    @{ DocRule = 'Framework 变更须 ADR'; CICheck = 'check-pr.ps1 [2]'; ScriptExists = (Test-Path (Join-Path $Root 'tools\check-pr.ps1')) },
    @{ DocRule = 'commit fixes #N 同步 PR 正文'; CICheck = 'check-pr.ps1 [3]'; ScriptExists = (Test-Path (Join-Path $Root 'tools\check-pr.ps1')) },
    @{ DocRule = '新对象登记 registry'; CICheck = 'check-registry.ps1 [1-3]'; ScriptExists = (Test-Path (Join-Path $Root 'tools\check-registry.ps1')) },
    @{ DocRule = '文档路径引用有效'; CICheck = 'check-registry.ps1 [5]'; ScriptExists = (Test-Path (Join-Path $Root 'tools\check-registry.ps1')) },
    @{ DocRule = '合并进 dev 后 issue 自动闭环'; CICheck = 'pr-merge.yml close-issues 作业（自检在 ci.yml，兜底对账 = B12）'; ScriptExists = (Test-Path (Join-Path $Root '.github\workflows\pr-merge.yml')) },
    @{ DocRule = '合并前置：CI 跑完且全绿'; CICheck = 'audit-flywheel.ps1 B11'; ScriptExists = (Test-Path (Join-Path $Root 'tools\audit-flywheel.ps1')) },
    @{ DocRule = 'issue 正文声明模型与 AI 工具'; CICheck = 'audit-flywheel.ps1 B13'; ScriptExists = (Test-Path (Join-Path $Root 'tools\audit-flywheel.ps1')) },
    @{ DocRule = '新建 issue 必须按模板填写（小节齐 + 有实质内容）'; CICheck = 'pr-merge.yml issue-guard 作业（自检在 ci.yml，判据 = check-issue-template.ps1）'; ScriptExists = (Test-Path (Join-Path $Root 'tools\check-issue-template.ps1')) },
    @{ DocRule = '标签以 .github/labels.json 为单一事实源'; CICheck = 'weekly.yml labels 作业 -Apply（对账 = B14）'; ScriptExists = (Test-Path (Join-Path $Root 'tools\sync-labels.ps1')) }
)
foreach ($r in $rules) {
    if (-not $r.ScriptExists) {
        $findings.Add("规则「$($r.DocRule)」在 workflow.md 有规定但 $($r.CICheck) 脚本不存在")
    }
}

# C2: MY-NOTES.md 是否被 gitignore（防误提交）
$gitignore = Read-Utf8 (Join-Path $Root '.gitignore')
if ($gitignore -notmatch 'MY-NOTES') {
    $findings.Add("MY-NOTES.md 未在 .gitignore 中——个人笔记可能被误提交")
}

# C3: 测试命令一致性——AGENTS.md 与 /test 技能的 dotnet test 过滤参数须一致
#     （漂移曾真实发生：/test 曾漏 Category!=Integration，集成测试未经声明跑上真实桌面）
$agentsLine = (Read-Utf8 (Join-Path $Root 'AGENTS.md')) -split "`n" |
    Where-Object { $_ -match 'dotnet test' } | Select-Object -First 1
$skillLine = (Read-Utf8 (Join-Path $Root '.claude\commands\test.md')) -split "`n" |
    Where-Object { $_ -match 'dotnet test SideDesk' } | Select-Object -First 1
if (-not $agentsLine -or -not $skillLine) {
    $findings.Add("AGENTS.md 或 /test 技能缺 dotnet test 命令——测试入口文档不完整")
} elseif (($agentsLine -match 'Category!=Integration') -ne ($skillLine -match 'Category!=Integration')) {
    $findings.Add("dotnet test 过滤参数漂移：AGENTS.md 与 /test 技能对 Category!=Integration 的处理不一致")
    $suggestions.Add("对齐两处命令（集成测试是否默认排除必须唯一定义）")
}

# ---------------------------------------------------------------------------
Write-Host "=== [D] E2E 冒烟（仅 CI 环境） ==="
# 显式跑集成套件防腐烂：Category=Integration 被有意排除出默认门禁（95162f6，防 GUI 污染桌面），
# 但"显式跑"若无任何周期执行点必然腐烂（ProcessHost.Process 恒 null 泄漏长期未发现即例证）。
# 仅在 CI 跑（GITHUB_ACTIONS）：本地执行会拉起真实 GUI 进程污染桌面。#32（test-mode）合入后由常规 CI 接管。
if ($env:GITHUB_ACTIONS -eq 'true') {
    & dotnet test (Join-Path $Root 'SideDesk.slnx') -c Debug --filter "Category=Integration" --nologo 2>&1 | Select-Object -Last 3 | Write-Host
    if ($LASTEXITCODE -ne 0) {
        $findings.Add("E2E 集成套件（Category=Integration）失败——长期无执行点的套件会腐烂，失败项须修或在用例内显式跳过环境依赖")
        $suggestions.Add("本地复现：dotnet test SideDesk.slnx -c Debug --filter Category=Integration（注意会拉起真实 SideDesk 进程）")
    } else {
        Write-Host "    E2E 冒烟通过"
    }
} else {
    Write-Host "    非 CI 环境跳过（避免在本地桌面拉起真实 GUI 进程）"
}

# ---------------------------------------------------------------------------
Write-Host "=== [E] 成本审计（#375） ==="
# 判据单源：占用阈值与静态判据都写在 tools/check-cost.ps1 里，这里只负责**周期性地跑一次**。
# 为什么不能只靠 CI 门禁：#375 的静态判据看的是「文件写对没有」，而 3.64 GB 是**跑出来的状态**。
# #372 实测正是这样——每个 workflow 文件单看都没写错（门禁全绿），产物照样涨到超配额 7 倍。
# 只有周期性查实际占用才拦得住这一类；两者是同一件事的两半，缺一不可。
$costScript = Join-Path $Root 'tools\check-cost.ps1'
if (Test-Path $costScript) {
    $costOut = & $costScript -Api 2>&1
    $costRc = $LASTEXITCODE
    $costOut | ForEach-Object { Write-Host "    $_" }
    if ($costRc -ne 0) {
        $findings.Add("Actions 存储占用越过告警线——超额度会直接产生费用，极端情况下冻结全部作业（#372 的成因）")
        $suggestions.Add("看明细：powershell -File tools/check-cost.ps1 -Api；回收入口：手动触发 maintenance.yml")
    }
} else {
    Write-Host "    tools/check-cost.ps1 不存在，跳过（它应在 tools/ 下，见 #375）"
}

# ---------------------------------------------------------------------------
Write-Host ''
Write-Host '=========================================='
Write-Host "飞轮健康审计报告"
Write-Host "=========================================="
Write-Host ("发现: {0} 项" -f $findings.Count)
foreach ($f in $findings) { Write-Host "  ⚠ $f" -ForegroundColor Yellow }
Write-Host ("建议: {0} 项" -f $suggestions.Count)
foreach ($s in $suggestions) { Write-Host "  → $s" -ForegroundColor Cyan }
if ($findings.Count -eq 0) { Write-Host "  ✅ 全部健康" -ForegroundColor Green }
Write-Host "=========================================="

# 自动建 issue（#537）：weekly.yml 以 -CreateIssue 调用；同标题已开着则跳过（避免每周重复开单）
if ($CreateIssue -and $findings.Count -gt 0) {
    $title = "飞轮健康审计：$($findings.Count) 项缺口（weekly 自动）"
    $existing = @(gh issue list --repo $Repo --state open --json title,number 2>$null | ConvertFrom-Json | Where-Object { $_.title -eq $title } | ForEach-Object { $_.number })
    if ($existing.Count -gt 0) {
        Write-Host ("    已有开着的审计 issue #{0}，跳过创建" -f $existing[0]) -ForegroundColor DarkGray
    } else {
        $bodyLines = @("weekly 自动审计发现 $($findings.Count) 项缺口。", "", "## 发现")
        $findings | ForEach-Object { $bodyLines += "- $_" }
        $bodyLines += @("", "## 建议")
        $suggestions | ForEach-Object { $bodyLines += "- $_" }
        $bodyLines += @("", "## AI 协作声明", "由 tools/audit-flywheel.ps1 -CreateIssue 脚本自动创建（未使用 AI 模型生成正文；见 docs/conventions.md 语言/声明规范）")
        $body = $bodyLines -join "`n"
        gh issue create --repo $Repo --title $title --body $body 2>&1 | ForEach-Object { Write-Host "    $_" }
    }
}

if ($findings.Count -gt 0) { exit 1 }
exit 0
