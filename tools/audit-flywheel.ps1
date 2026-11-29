# =============================================================================
# audit-flywheel.ps1 — 飞轮健康审计（[FLY-5] 周期层）
# 检查飞轮各环节的健康度，发现缺口输出报告；供 CI 周期任务或手动执行。
# 输出：控制台报告 + 建议创建的 issue 清单
# 退出码：0=健康 / 1=有缺口（不阻断 CI，仅报告——缺口由人或定时任务转 issue）
# =============================================================================
param(
    # #537：audit.yml（拆文件前是 weekly.yml）传 -CreateIssue，但本脚本 param() 一直没有该开关（2026-09-22 合并丢参），
    # 传参即报「找不到参数」→ 自动建 issue 路径静默失效。补回并实现。
    [switch]$CreateIssue,
    # #606：使用口径判据（B15/B16/B17）与 #626 零 CI 记录判据（B21）的自检——不联网、不读仓库，只用固定夹具跑下方 Test-* 纯函数。
    # 为什么必须有：判据写坏的典型表现恰好是「今天没有不合规项」，与真合规外观完全相同（B11 的教训）。
    [switch]$SelfTest
)

$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$Repo = if ($env:GITHUB_REPOSITORY) { $env:GITHUB_REPOSITORY } else { 'gozhhu/sidedesk-win' }

$findings = New-Object System.Collections.Generic.List[string]
$suggestions = New-Object System.Collections.Generic.List[string]

function Read-Utf8([string]$path) { [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) }

# ---------------------------------------------------------------------------
# #606 GitHub 使用口径的三条判据（workflow.md「GitHub 使用规范」节）：
#   ① Test-PriorityLabelUsage — 标签用途：每个 issue 恰好一个 P0~P3
#   ② Test-MilestoneUsage     — 里程碑批次语义：同时只开一个 + 命名 v<版本> <主题>
#   ③ Test-ReviewUsage        — 评审信号：零评审 / 打回未在原分支返工 / PR 带类型或优先级标签
#
# 判据一律写成纯函数（输入是已取好的数据，不自己调 gh）。理由是失败形态：判据写坏的表现恰好是
# 「今天没有不合规项」——与真合规长得一样。纯函数才能用 -SelfTest 拿固定夹具注入验证；数据取不到
# 时由调用方记 finding（同 B11/B12/B13：不静默跳过）。

function Test-PriorityLabelUsage {
    # 输入：issue 对象数组（number / labels：名称字符串数组）。
    # 只看「有标签」的 issue——「一个标签都没有」由 B2 报，两条判据互补，同一件事不报两次。
    param([array]$Issues)
    $out = @()
    foreach ($iss in @($Issues)) {
        $names = @($iss.labels)
        if ($names.Count -eq 0) { continue }
        $prio = @($names | Where-Object { $_ -match '^P[0-3]$' })
        if ($prio.Count -eq 0) {
            $out += "issue #$($iss.number) 有标签但没有优先级标签——优先级恰好一个（P0~P3），它是排期时的唯一依据"
        } elseif ($prio.Count -gt 1) {
            $out += "issue #$($iss.number) 打了 $($prio.Count) 个优先级标签（$($prio -join '/')）——优先级必须恰好一个，多打等于没人能判以哪个为准"
        }
    }
    return $out
}

function Test-MilestoneUsage {
    # 输入：里程碑对象数组（title / state）。判据见 workflow.md「里程碑使用规范」：
    #   · 批次型（`v<版本> <主题>`）：**恰好一个**开放——一个里程碑 = 一个验收批次 = 一次主人验收
    #   · 池型（`backlog <说明>`）：**至多一个**开放——装批次之外的真待办（#608 裁定）
    # 池的存在不豁免"每个 open issue 都要有归属"（B1）：池本身就是一种归类。
    param([array]$Milestones)
    $out = @()
    $open = @($Milestones | Where-Object { $_.state -eq 'open' })
    $batches = @($open | Where-Object { [string]$_.title -match '^v\d' })
    $pools = @($open | Where-Object { [string]$_.title -match '^backlog\s' })
    if ($batches.Count -gt 1) {
        $titles = @($batches | ForEach-Object { $_.title })
        $out += "同时开放 $($batches.Count) 个批次型里程碑（$($titles -join ' / ')）——一个里程碑 = 一个验收批次，批次型同时只开一个，否则「这批什么时候能验收」无法回答"
    }
    if ($pools.Count -gt 1) {
        $titles = @($pools | ForEach-Object { $_.title })
        $out += "同时开放 $($pools.Count) 个池型里程碑（$($titles -join ' / ')）——待排期池只该有一个，多个池等于把「没归类」换了个地方藏"
    }
    foreach ($m in $open) {
        if ([string]$m.title -notmatch '^(v\d+(\.\d+)*|backlog)\s+\S') {
            $out += "里程碑「$($m.title)」命名不符——批次型写 v<版本> <主题>（例：v1.2 飞轮加固），池型写 backlog <说明>（例：backlog 待排期）"
        }
    }
    return $out
}

function Test-ReviewUsage {
    # 输入：PR 对象数组（number / isDraft / createdAt / reviews：state+submittedAt / reviewDecision / commits：committedDate）
    # 判据见 workflow.md「评审（review）规范」节。
    # 注意：**PR 的分类（类型/优先级/归属）不在这里判**——那是 B20 的事（2026-10-10 #612 修正：
    # 旧版此处判"PR 带类型/优先级标签即违规"，方向写反了，见 B20 的说明）。
    param([array]$PullRequests, [int]$ZeroReviewDays = 3)
    $out = @()
    foreach ($pr in @($PullRequests)) {
        if ($pr.isDraft) { continue }
        $reviews = @($pr.reviews)
        if ($reviews.Count -eq 0) {
            # ① 评审真空：非 Draft 的 PR 进了评审队列就必须有人评
            $days = [int]((Get-Date).ToUniversalTime() - ([datetime]$pr.createdAt).ToUniversalTime()).TotalDays
            if ($days -ge $ZeroReviewDays) {
                $out += "PR #$($pr.number)（非 Draft）开放 $days 天仍无任何评审——评审链路断了（gh pr view $($pr.number)）"
            }
            continue
        }
        if ($pr.reviewDecision -eq 'CHANGES_REQUESTED') {
            # ② 打回后必须在**原分支**返工：最后一次提交应晚于最后一次打回
            $lastReject = @($reviews | Where-Object { $_.state -eq 'CHANGES_REQUESTED' } |
                Sort-Object { [datetime]$_.submittedAt } | Select-Object -Last 1)
            $lastCommit = @($pr.commits | Sort-Object { [datetime]$_.committedDate } | Select-Object -Last 1)
            if ($lastReject.Count -gt 0 -and $lastCommit.Count -gt 0 -and
                ([datetime]$lastCommit[0].committedDate).ToUniversalTime() -lt ([datetime]$lastReject[0].submittedAt).ToUniversalTime()) {
                $out += "PR #$($pr.number) 被打回后未在原分支返工（最后一次提交早于最后一次 CHANGES_REQUESTED）——返工就在原分支继续提交，不换分支"
            }
        }
    }
    return $out
}

function Test-PullRequestClassification {
    # 输入：PR 对象数组（number / labels：名称数组 / milestone：标题或 $null）。
    # 判据见 workflow.md「PR 属性面」（#612 修正）：**PR 与 issue 同样分类**——
    # 类型标签恰好一个、优先级标签恰好一个、有归属（批次型或池型里程碑）。
    # **含 Draft**：与 B17/B18「非 Draft 起判」不同，分类不看 isDraft——Draft 豁免的是评审（B17）与
    # 正文结构（B18），因为那两项的前提是"已进入验收"；分类不是，一条草稿同样占着队列位置、同样属于
    # 某个批次（#619 实测：补齐 13 条后新开的 Draft PR 又零标签零归属，被误当成"草稿可先欠着"）。
    # 故本函数**不收 isDraft 参数、也不按它跳过**——自检夹具里 Draft 与本函数的组合要有回归位。
    # 为什么与 issue 对称：PR 是 issue 的载体，分类缺失则队列排不出优先级、批次看板上看不见在飞的活；
    # 旧版规范把"历史 0/100 没挂过"当成约定写死了"PR 不挂标签"，方向是反的（缺得越彻底越"合规"）。
    param([array]$PullRequests)
    $out = @()
    $types = @('bug', 'enhancement', 'refactor', 'documentation')
    foreach ($pr in @($PullRequests)) {
        $names = @($pr.labels)
        $type = @($names | Where-Object { $types -contains $_ })
        $prio = @($names | Where-Object { $_ -match '^P[0-3]$' })
        $missing = @()
        if ($type.Count -ne 1) { $missing += "类型标签 $($type.Count) 个（恰好一个）" }
        if ($prio.Count -ne 1) { $missing += "优先级标签 $($prio.Count) 个（恰好一个）" }
        if ([string]::IsNullOrWhiteSpace([string]$pr.milestone)) { $missing += '无里程碑归属' }
        if ($missing.Count -gt 0) {
            $draftNote = if ($pr.isDraft) { '（Draft 同样适用——草稿不豁免分类）' } else { '' }
            $out += "PR #$($pr.number) 分类不完整：$($missing -join ' / ')$draftNote——PR 与 issue 同款分类（通常继承所关联 issue 的类型与优先级）"
        }
    }
    return $out
}

function Test-PullRequestBody {
    # 输入：PR 对象数组（number / isDraft / body）。
    # 判据见 workflow.md「PR 属性面」：**非 Draft** 的 PR 正文须含模板三节（语义节齐全即可，
    # 标题文本包含即算，级别不限，同义写法如「变更记录」及英文模板标题也认——与 check-issue-template 同口径：
    # 判的是"有没有这一节"，不是"标题抄得准不准"）。
    # Draft 不判：它的定义就是"还在写"（Draft 起步的意义是不进正式验收）。
    # 为什么值得单列：check-pr.ps1 只认正文里的**关键字**（[1]/[3]/[4]），不认**结构**——
    # 于是缺节 PR 一路开到现在（2026-10-10 实测 #553）。关键字防断链，结构防"没有验收依据"。
    param([array]$PullRequests)
    $out = @()
    foreach ($pr in @($PullRequests)) {
        if ($pr.isDraft) { continue }
        $body = [string]$pr.body
        $missing = @()
        if ($body -notmatch '(?m)^#{1,6}\s*(关联|related)') { $missing += '关联 issue' }
        if ($body -notmatch '(?m)^#{1,6}\s*(变更说明|变更记录|改动说明|summary|changes)') { $missing += '变更说明' }
        if ($body -notmatch '(?m)^#{1,6}\s*(自查|检查清单|self[- ]?check|checklist)') { $missing += '自查清单' }
        if ($missing.Count -gt 0) {
            $out += "PR #$($pr.number)（非 Draft）正文缺模板节：$($missing -join ' / ')——验收依据不完整（模板见 .github/PULL_REQUEST_TEMPLATE.md）"
        }
    }
    return $out
}

function Test-SessionConsumptionDisclosure {
    # 输入：PR 对象数组（number / body）。
    # 判据见 conventions.md「AI 协作声明 → 会话消耗声明」：正文出现会话消耗声明时，必须同时给出
    # 「缓存命中 / 未命中 / 输出」三类字段。只判**字段面**——数值真伪 CI 里判不了（没有会话 transcript），
    # 判据不假装能判（#621 立）。
    # 触发面刻意收窄到「本会话 token」这一短语：宽泛匹配 token 会把讨论登录 token、token 词元的
    # 普通 PR 全卷进来，制造噪声换来零信号。
    param([array]$PullRequests)
    $out = @()
    foreach ($pr in @($PullRequests)) {
        $body = [string]$pr.body
        if ($body -notmatch '本会话\s*token') { continue }
        $missing = @()
        if ($body -notmatch '缓存命中') { $missing += '缓存命中' }
        if ($body -notmatch '未命中') { $missing += '未命中' }
        if ($body -notmatch '输出') { $missing += '输出' }
        if ($missing.Count -gt 0) {
            $out += "PR #$($pr.number) 正文有会话 token 消耗声明，但缺字段：$($missing -join ' / ')——口径见 conventions.md「会话消耗声明」"
        }
    }
    return $out
}

function Test-ZeroCiRecords {
    # 输入：PR 对象数组（number / isDraft / checkRuns）。checkRuns = head SHA 上的 check-run 条数；
    # $null = 取不到该 PR 的 check-runs（审计自身未生效，必须报——同 B11/B12，不静默跳过）。
    # 判据（#626）：开放的**非 Draft** PR 必须至少有一条 CI 记录——合并前置条件③「一条 check 都没有
    # 就合并 = 绕过门禁」。零记录此前是「安静的空白」：纯文档 PR 命中 paths-ignore（该支已由 #590 的
    # change-scan 常绿记录作业终结）、栈式 base / 冲突态也可能零 run，而 B6 管不到（「无 check」不是红灯）。
    # 本判据把空白变红灯；Draft 豁免（判据起点定为非 Draft，验收期未到）。
    param([array]$PullRequests)
    $out = @()
    foreach ($pr in @($PullRequests)) {
        if ($pr.isDraft) { continue }
        if ($null -eq $pr.checkRuns) {
            $out += "PR #$($pr.number) 取 head SHA 的 check-runs 失败——零 CI 记录审计对本条未生效"
            continue
        }
        if ([int]$pr.checkRuns -eq 0) {
            $out += "PR #$($pr.number) head SHA 上零 check-run——未验证状态不可见（合并前置条件③不成立；归因路径：paths-ignore／栈式 base／冲突态，见 #626）"
        }
    }
    return $out
}

# ---------------------------------------------------------------------------
# #606/#612/#621 自检：固定夹具跑使用口径判据（不联网、不读仓库）
if ($SelfTest) {
    Write-Host '=== audit-flywheel -SelfTest（#606 使用口径判据） ==='
    $fails = New-Object System.Collections.Generic.List[string]
    function Check([string]$Name, [int]$Expected, [array]$Actual) {
        # 注意 @($null).Count 是 1——函数「无 finding」时返回空数组，到调用方就是 $null，
        # 不显式判空会把「合规」读成「1 条 finding」（本自检首跑就踩到）。
        $n = if ($null -eq $Actual) { 0 } else { @($Actual).Count }
        if ($n -eq $Expected) {
            Write-Host ("    OK   {0}（{1} 条）" -f $Name, $n) -ForegroundColor Green
        } else {
            Write-Host ("    FAIL {0}：期望 {1} 条，实际 {2} 条 → {3}" -f $Name, $Expected, $n, ((@($Actual)) -join ' / ')) -ForegroundColor Red
            $fails.Add($Name)
        }
    }
    $old = (Get-Date).ToUniversalTime().AddDays(-5).ToString('o')
    $fresh = (Get-Date).ToUniversalTime().AddMinutes(-1).ToString('o')

    Check '优先级恰好一个 → 合规' 0 (Test-PriorityLabelUsage -Issues @(
        @{ number = 1; labels = @('bug', 'P2') }))
    Check '有标签无优先级 → 1 条' 1 (Test-PriorityLabelUsage -Issues @(
        @{ number = 2; labels = @('bug') }))
    Check '单独 deferred 仍算缺优先级 → 1 条' 1 (Test-PriorityLabelUsage -Issues @(
        @{ number = 3; labels = @('deferred') }))
    Check '两个优先级 → 1 条' 1 (Test-PriorityLabelUsage -Issues @(
        @{ number = 4; labels = @('P1', 'P2') }))
    Check '零标签 → 0 条（交给 B2，不重复报）' 0 (Test-PriorityLabelUsage -Issues @(
        @{ number = 5; labels = @() }))
    Check '多 issue 聚合只报不合规的那些' 2 (Test-PriorityLabelUsage -Issues @(
        @{ number = 6; labels = @('documentation', 'P3') },
        @{ number = 7; labels = @('P0', 'P0') },
        @{ number = 8; labels = @('enhancement') }))

    Check '单个合规批次型里程碑 → 0 条' 0 (Test-MilestoneUsage -Milestones @(
        @{ title = 'v1.2 飞轮加固'; state = 'open' }))
    Check '批次型 + 池型各一个 → 0 条（#608 裁定）' 0 (Test-MilestoneUsage -Milestones @(
        @{ title = 'v1.2 飞轮加固'; state = 'open' },
        @{ title = 'backlog 待排期'; state = 'open' }))
    Check '批型与池型都只报一次（无重复 finding）' 1 (Test-MilestoneUsage -Milestones @(
        @{ title = 'v1.2 飞轮加固'; state = 'open' },
        @{ title = 'v1.3 内核'; state = 'open' },
        @{ title = 'backlog 待排期'; state = 'open' }))
    Check '两个批次型 → 1 条' 1 (Test-MilestoneUsage -Milestones @(
        @{ title = 'v1.2 飞轮加固'; state = 'open' },
        @{ title = 'v1.3 内核'; state = 'open' }))
    Check '两个池型 → 1 条' 1 (Test-MilestoneUsage -Milestones @(
        @{ title = 'backlog 待排期'; state = 'open' },
        @{ title = 'backlog 杂项'; state = 'open' }))
    Check '命名不符（既非批次型也非池型）→ 1 条' 1 (Test-MilestoneUsage -Milestones @(
        @{ title = '第三批改进'; state = 'open' }))
    Check '已关闭的里程碑不计入并行 → 0 条' 0 (Test-MilestoneUsage -Milestones @(
        @{ title = 'v1.2 飞轮加固'; state = 'open' },
        @{ title = 'v1.1 持续改进'; state = 'closed' }))

    Check 'Draft 零评审 → 0 条' 0 (Test-ReviewUsage -PullRequests @(
        @{ number = 10; isDraft = $true; createdAt = $old; labels = @(); reviews = @(); reviewDecision = ''; commits = @(@{ committedDate = $old }) }))
    Check '非 Draft 零评审超 3 天 → 1 条' 1 (Test-ReviewUsage -PullRequests @(
        @{ number = 11; isDraft = $false; createdAt = $old; labels = @(); reviews = @(); reviewDecision = ''; commits = @(@{ committedDate = $fresh }) }))
    Check '非 Draft 零评审但刚开 → 0 条' 0 (Test-ReviewUsage -PullRequests @(
        @{ number = 12; isDraft = $false; createdAt = $fresh; labels = @(); reviews = @(); reviewDecision = ''; commits = @(@{ committedDate = $fresh }) }))
    Check '打回后已在原分支返工 → 0 条' 0 (Test-ReviewUsage -PullRequests @(
        @{ number = 13; isDraft = $false; createdAt = $old; labels = @(); reviewDecision = 'CHANGES_REQUESTED'
           reviews = @(@{ state = 'CHANGES_REQUESTED'; submittedAt = $old }); commits = @(@{ committedDate = $fresh }) }))
    Check '打回后未返工 → 1 条' 1 (Test-ReviewUsage -PullRequests @(
        @{ number = 14; isDraft = $false; createdAt = $old; labels = @(); reviewDecision = 'CHANGES_REQUESTED'
           reviews = @(@{ state = 'CHANGES_REQUESTED'; submittedAt = $fresh }); commits = @(@{ committedDate = $old }) }))
    Check 'Approve 的 PR 不再报评审真空 → 0 条' 0 (Test-ReviewUsage -PullRequests @(
        @{ number = 17; isDraft = $false; createdAt = $old; labels = @(); reviewDecision = 'APPROVED'
           reviews = @(@{ state = 'APPROVED'; submittedAt = $fresh }); commits = @(@{ committedDate = $old }) }))
    Check '评审判据不再管标签（PR 带类型标签不影响评审结论）→ 0 条' 0 (Test-ReviewUsage -PullRequests @(
        @{ number = 18; isDraft = $false; createdAt = $fresh; labels = @('bug', 'P1'); reviews = @(@{ state = 'APPROVED'; submittedAt = $fresh }); reviewDecision = 'APPROVED'; commits = @(@{ committedDate = $fresh }) }))

    Check 'PR 分类齐全 → 0 条' 0 (Test-PullRequestClassification -PullRequests @(
        @{ number = 30; labels = @('bug', 'P1'); milestone = 'v1.2 飞轮加固' }))
    Check 'PR 缺类型 → 1 条' 1 (Test-PullRequestClassification -PullRequests @(
        @{ number = 31; labels = @('P2'); milestone = 'v1.2 飞轮加固' }))
    Check 'PR 缺优先级 → 1 条' 1 (Test-PullRequestClassification -PullRequests @(
        @{ number = 32; labels = @('documentation'); milestone = 'v1.2 飞轮加固' }))
    Check 'PR 优先级打了两个 → 1 条' 1 (Test-PullRequestClassification -PullRequests @(
        @{ number = 33; labels = @('enhancement', 'P1', 'P2'); milestone = 'v1.2 飞轮加固' }))
    Check 'PR 类型打了两个 → 1 条' 1 (Test-PullRequestClassification -PullRequests @(
        @{ number = 34; labels = @('bug', 'refactor', 'P1'); milestone = 'v1.2 飞轮加固' }))
    Check 'PR 无归属（池型也算归属）→ 缺里程碑报 1 条，进池则不报' 1 (Test-PullRequestClassification -PullRequests @(
        @{ number = 35; labels = @('enhancement', 'P2'); milestone = $null },
        @{ number = 36; labels = @('enhancement', 'P2'); milestone = 'backlog 待排期' }))
    Check 'PR 三项全缺 → 1 条（合并列出）' 1 (Test-PullRequestClassification -PullRequests @(
        @{ number = 37; labels = @(); milestone = '' }))
    Check '依赖升级 PR 也须分类（dependencies 不代替类型/优先级）→ 1 条' 1 (Test-PullRequestClassification -PullRequests @(
        @{ number = 38; labels = @('dependencies'); milestone = 'v1.2 飞轮加固' }))
    # Draft 与本函数的组合（#619 实测的漏网点）：分类不看 isDraft——B17/B18 是"非 Draft 起判"，
    # B20 不是，夹具把这两个方向都钉住，免得日后有人"顺手"给它加一句 if ($pr.isDraft) { continue }。
    Check 'Draft PR 分类齐全 → 0 条（Draft 本身不构成违规）' 0 (Test-PullRequestClassification -PullRequests @(
        @{ number = 39; isDraft = $true; labels = @('bug', 'P1'); milestone = 'v1.2 飞轮加固' }))
    Check 'Draft PR 零标签零归属也报 → 1 条（草稿不豁免分类，#619 实测）' 1 (Test-PullRequestClassification -PullRequests @(
        @{ number = 40; isDraft = $true; labels = @(); milestone = '' }))
    # 条数相同也可能是别的命中，故对 Draft 那条的**文本**再断言一次：必须点明"草稿不豁免分类"，
    # 否则读者看到 finding 只知道缺标签，不知道 Draft 不是理由。
    $draftFindingText = (Test-PullRequestClassification -PullRequests @(
        @{ number = 40; isDraft = $true; labels = @(); milestone = '' })) -join ' '
    if ($draftFindingText -notmatch '草稿不豁免分类') {
        Write-Host '    FAIL Draft 的 finding 未点明「草稿不豁免分类」（只有条数断言会漏掉这一层）' -ForegroundColor Red
        $fails.Add('Draft finding 文本')
    } else {
        Write-Host '    OK   Draft 的 finding 点明「草稿不豁免分类」' -ForegroundColor Green
    }

    $fullBody = "## 关联 issue`n`n- fixes #1`n`n## 变更说明`n`n改了 X`n`n## 自查清单`n`n- [x] 测试全绿"
    Check '非 Draft 三节齐全 → 0 条' 0 (Test-PullRequestBody -PullRequests @(
        @{ number = 20; isDraft = $false; body = $fullBody }))
    Check 'Draft 缺节不判 → 0 条' 0 (Test-PullRequestBody -PullRequests @(
        @{ number = 21; isDraft = $true; body = '## 为什么`n`n随口写的' }))
    Check '非 Draft 缺「自查清单」→ 1 条' 1 (Test-PullRequestBody -PullRequests @(
        @{ number = 22; isDraft = $false; body = "## 关联 issue`n`n- fixes #1`n`n## 变更说明`n`n改了 X" }))
    Check '非 Draft 三节全缺 → 1 条（合并列出）' 1 (Test-PullRequestBody -PullRequests @(
        @{ number = 23; isDraft = $false; body = "## 为什么`n`n自定义结构`n`n关联 #1" }))
    Check '标题级别不限（三级也算齐）→ 0 条' 0 (Test-PullRequestBody -PullRequests @(
        @{ number = 24; isDraft = $false; body = "### 关联 issue`n`n- fixes #1`n`n### 变更说明`n`nX`n`n### 自查清单`n`n- [x] Y" }))
    Check '同义标题「变更记录」算齐 → 0 条（#601 实测形态）' 0 (Test-PullRequestBody -PullRequests @(
        @{ number = 26; isDraft = $false; body = "## 关联 issue`n`n- fixes #1`n`n## 变更记录`n`nX`n`n## 自查`n`n- [x] Y" }))
    Check '英文模板三节齐全 → 0 条' 0 (Test-PullRequestBody -PullRequests @(
        @{ number = 27; isDraft = $false; body = "## Related issue(s)`n`n- Related #1`n`n## Summary`n`nUpdated docs`n`n## Self-check`n`n- [x] Docs checked" }))
    Check '英文模板缺「Self-check」→ 1 条' 1 (Test-PullRequestBody -PullRequests @(
        @{ number = 28; isDraft = $false; body = "## Related issue(s)`n`n- Related #1`n`n## Summary`n`nUpdated docs" }))
    $combined = @()
    $combined += @(Test-ReviewUsage -PullRequests @(
        @{ number = 25; isDraft = $false; createdAt = $old; labels = @(); reviews = @(); reviewDecision = ''; commits = @(@{ committedDate = $fresh }) }))
    $combined += @(Test-PullRequestBody -PullRequests @(
        @{ number = 25; isDraft = $false; body = '无结构' }))
    Check '缺节与评审真空可同时命中（两条独立 finding）' 2 ($combined | Where-Object { $_ })

    Check '会话声明三字段齐全 → 0 条' 0 (Test-SessionConsumptionDisclosure -PullRequests @(
        @{ number = 30; body = '**本会话 token 消耗**：缓存命中输入 100 ／未命中输入 20 ／输出 5，合计 125' }))
    Check '会话声明缺「未命中」→ 1 条' 1 (Test-SessionConsumptionDisclosure -PullRequests @(
        @{ number = 31; body = '**本会话 token 消耗**：输入 120 ／输出 5' }))
    Check '无会话声明不判（普通提到 token / 缓存命中）→ 0 条' 0 (Test-SessionConsumptionDisclosure -PullRequests @(
        @{ number = 32; body = '登录态用 token；缓存命中率 90%，输出走 WebSocket' }))
    Check '多 PR 只报不合规的那些 → 1 条' 1 (Test-SessionConsumptionDisclosure -PullRequests @(
        @{ number = 33; body = '**本会话 token 消耗**：缓存命中输入 1 ／未命中输入 2 ／输出 3' },
        @{ number = 34; body = '本会话 token 消耗约 2.0×10⁵（窗口占用）' }))

    # B21（#626）：零 CI 记录的「安静的空白」必须变红灯
    Check '非 Draft 零 check-run → 1 条（安静的空白可见化）' 1 (Test-ZeroCiRecords -PullRequests @(
        @{ number = 60; isDraft = $false; checkRuns = 0 }))
    Check '非 Draft 有 check-run → 0 条' 0 (Test-ZeroCiRecords -PullRequests @(
        @{ number = 61; isDraft = $false; checkRuns = 7 }))
    Check 'Draft 零 check-run 不判 → 0 条（判据起点为非 Draft，#626）' 0 (Test-ZeroCiRecords -PullRequests @(
        @{ number = 62; isDraft = $true; checkRuns = 0 }))
    Check '取 check-run 失败必须报 → 1 条（不静默跳过，同 B11/B12 口径）' 1 (Test-ZeroCiRecords -PullRequests @(
        @{ number = 63; isDraft = $false; checkRuns = $null }))

    if ($fails.Count -gt 0) {
        Write-Host ("自检失败 {0} 项：{1}" -f $fails.Count, ($fails -join '；')) -ForegroundColor Red
        exit 1
    }
    Write-Host '自检通过：六族判据（使用口径 B15-B20 + 零 CI 记录 B21）在固定夹具上给出预期结论' -ForegroundColor Green
    exit 0
}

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
    # 池型里程碑（backlog *）不在此列：它不是验收批次，没有"完结"这个事件（#608 裁定）。
    # 实现注意：PS 5.1 调 gh 会剥掉 jq 里的双引号（"open"→open→function not found），故 JSON 过滤一律走 ConvertFrom-Json
    $msAll = @(gh api repos/$Repo/milestones 2>$null | ConvertFrom-Json)
    $milestones = @($msAll | Where-Object { $_.open_issues -eq 0 -and $_.state -eq 'open' -and $_.title -notmatch '^backlog\s' } | ForEach-Object { $_.title })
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
        $findings.Add("$($staleBranches.Count) 个已合并未删分支（$($staleBranches -join ', ')）——零风险清理（仓库已开 delete_branch_on_merge；仍出现即说明存在绕过自动回收的路径，#697）")
    }
    if ($orphanBranches.Count -gt 0) {
        $findings.Add("$($orphanBranches.Count) 个无开放 PR 挂靠的分支（$($orphanBranches -join ', ')）——合并态见上一条；本条多为「已关闭未合并」的载体（自动回收不覆盖，#697），逐条核对关联 PR 状态：已被取代/方案弃用即删除，仍待办则补 PR")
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
    # ⚠️ **同名 check 只算最后一次**：验证链两个工作流都有 `cancel-in-progress: true`，同一分支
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
    # 为什么只报「清单外」这一类：缺失与颜色/描述漂移由 prune.yml 的 labels 作业 -Apply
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

    # B15/B16/B17/B18 (#606) + B19 token (#621) + B20 分类 (#612)：GitHub 使用口径（workflow.md「GitHub 使用规范」节）
    #
    # 与既有检查的分工（避免同一件事报两次）：
    #   B2 报「issue 一个标签都没有」→ B15 只报「有标签但优先级不恰好一个」
    #   B3 报「完结里程碑缺回顾」    → B16 只报「批次型/池型并行数 + 命名」
    #   B6/B7 报「CI 红灯 / 久未更新」→ B17 只报评审侧（零评审 / 打回未返工）
    #   check-pr 报「正文关键字」    → B18 只报「正文结构缺节」
    #   （issue 侧无对应项）          → B20 只报「PR 分类不完整」——与 issue 的 B1/B15 对称（#612）
    # 判据是上方五个纯函数，由 -SelfTest 用固定夹具守；数据取不到时记 finding（不静默跳过）。
    $usageMissing = @()

    # B15: 标签使用口径——每个 issue 恰好一个优先级标签
    $issueRaw = gh issue list -R $Repo --state open --limit 100 --json number,labels 2>$null
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($issueRaw)) {
        $usageMissing += 'B15'
    } else {
        $issueObjs = @(($issueRaw | ConvertFrom-Json) | ForEach-Object {
            @{ number = $_.number; labels = @($_.labels | ForEach-Object { $_.name }) }
        })
        foreach ($f in (Test-PriorityLabelUsage -Issues $issueObjs)) { $findings.Add($f) }
    }

    # B16: 里程碑使用口径——批次型恰好一个 + 池型至多一个 + 命名两式之一
    $msRaw = gh api repos/$Repo/milestones 2>$null
    if ($LASTEXITCODE -ne 0) {
        $usageMissing += 'B16'
    } else {
        $msObjs = @()
        if (-not [string]::IsNullOrWhiteSpace($msRaw)) {
            $msObjs = @(($msRaw | ConvertFrom-Json) | ForEach-Object { @{ title = $_.title; state = $_.state } })
        }
        foreach ($f in (Test-MilestoneUsage -Milestones $msObjs)) { $findings.Add($f) }
    }

    # B17/B18/B20: 评审口径 + PR 正文结构 + PR 分类（同一次 PR 列表，正文与里程碑一并取回，不额外发请求）
    $prRaw = gh pr list -R $Repo --state open --limit 50 --json number,isDraft,createdAt,labels,body,milestone 2>$null
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($prRaw)) {
        $usageMissing += 'B17/B18/B20'
    } else {
        $prObjs = @()
        foreach ($p in @($prRaw | ConvertFrom-Json)) {
            # reviewDecision 与 reviews 只在 pr view 上稳定（pr list 的 reviewDecision 对 Draft/新增评审不可靠），
            # 故逐 PR 取一次；PR 数量本就是队列深度，代价可接受。
            $detailRaw = gh pr view $p.number -R $Repo --json reviews,commits,reviewDecision 2>$null
            if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($detailRaw)) {
                $findings.Add("B17 取 PR #$($p.number) 的 reviews/commits 失败——该 PR 本次未判（不静默跳过）")
                continue
            }
            $d = $detailRaw | ConvertFrom-Json
            $prObjs += @{
                number         = $p.number
                isDraft        = [bool]$p.isDraft
                createdAt      = $p.createdAt
                body           = [string]$p.body
                labels         = @($p.labels | ForEach-Object { $_.name })
                milestone      = if ($p.milestone) { [string]$p.milestone.title } else { '' }
                reviews        = @($d.reviews)
                reviewDecision = [string]$d.reviewDecision
                commits        = @($d.commits)
            }
        }
        $reviewFindings = @(Test-ReviewUsage -PullRequests $prObjs | Where-Object { $_ })
        foreach ($f in $reviewFindings) { $findings.Add($f) }
        if ($reviewFindings.Count -gt 0) {
            $suggestions.Add("评审侧的处理：零评审的 PR 转 Ready 后即指定 reviewer 催审；被打回的在原分支返工后 push")
        }
        $bodyFindings = @(Test-PullRequestBody -PullRequests $prObjs | Where-Object { $_ })
        foreach ($f in $bodyFindings) { $findings.Add($f) }
        if ($bodyFindings.Count -gt 0) {
            $suggestions.Add("按 .github/PULL_REQUEST_TEMPLATE.md 补齐正文三节（关联 issue / 变更说明 / 自查清单）——正文是验收依据")
        }
        # B20: PR 与 issue 同款分类（workflow.md「PR 属性面」，#612）
        $classFindings = @(Test-PullRequestClassification -PullRequests $prObjs | Where-Object { $_ })
        foreach ($f in $classFindings) { $findings.Add($f) }
        if ($classFindings.Count -gt 0) {
            $suggestions.Add("给 PR 补分类（一个类型 + 恰好一个优先级 + 归属），通常继承所关联 issue 的分类——见 workflow.md「PR 属性面」")
        }
        # B19: 会话 token 消耗声明的字段面（conventions.md「会话消耗声明」，#621）
        $consumptionFindings = @(Test-SessionConsumptionDisclosure -PullRequests $prObjs | Where-Object { $_ })
        foreach ($f in $consumptionFindings) { $findings.Add($f) }
        if ($consumptionFindings.Count -gt 0) {
            $suggestions.Add("会话 token 消耗写真实消耗（transcript 的 message.usage 累计，按 message.id 去重），输入拆「缓存命中／未命中」并另列输出；别拿 get_usage 的上下文占用充当消耗——那是窗口填充量，差 1~2 个数量级")
        }
    }

    if ($usageMissing.Count -gt 0) {
        # 同 B11/B12/B13：取不到数据必须报出来
        $findings.Add("$($usageMissing -join '/') 取数据失败——GitHub 使用口径审计本次未生效")
    }

    # B21: 零 CI 记录的开放非 Draft PR（#626）——把「安静的空白」变红灯。
    # 口径 = head SHA 上的 check-run 条数（与 #626 正文的核验表同源）。#590 落地后每条 PR 至少应有
    # change-scan 一条记录；命中即「栈式 base／冲突态／触发失效」之一，都需人工归因（#576 纪律）。
    $zeroCiObjs = @()
    $openPrRaw = gh pr list -R $Repo --state open --json number,isDraft,headRefOid 2>$null
    if ([string]::IsNullOrWhiteSpace($openPrRaw)) {
        $findings.Add('B21 取开放 PR 失败（gh pr list --state open 无输出）——零 CI 记录审计本次未生效')
    } else {
        foreach ($pr in @($openPrRaw | ConvertFrom-Json)) {
            $runsRaw = gh api "repos/$Repo/commits/$($pr.headRefOid)/check-runs" 2>$null
            $total = $null
            if (-not [string]::IsNullOrWhiteSpace($runsRaw)) {
                try { $total = [int](($runsRaw | ConvertFrom-Json).total_count) } catch { $total = $null }
            }
            $zeroCiObjs += @{ number = $pr.number; isDraft = $pr.isDraft; checkRuns = $total }
        }
        $zeroCiFindings = @(Test-ZeroCiRecords -PullRequests $zeroCiObjs | Where-Object { $_ })
        foreach ($f in $zeroCiFindings) { $findings.Add($f) }
        if ($zeroCiFindings.Count -gt 0) {
            $suggestions.Add('零记录 PR 先核 verify 是否被触发（gh pr checks N）；栈式 base 可推一次提交或改 base 重触发；归因路径见 #626')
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
    @{ DocRule = '合并进 dev 后 issue 自动闭环'; CICheck = 'close-issues.yml（自检在 verify.yml，兜底对账 = B12）'; ScriptExists = (Test-Path (Join-Path $Root '.github\workflows\close-issues.yml')) },
    @{ DocRule = '合并前置：CI 跑完且全绿'; CICheck = 'audit-flywheel.ps1 B11'; ScriptExists = (Test-Path (Join-Path $Root 'tools\audit-flywheel.ps1')) },
    @{ DocRule = 'issue 正文声明模型与 AI 工具'; CICheck = 'audit-flywheel.ps1 B13'; ScriptExists = (Test-Path (Join-Path $Root 'tools\audit-flywheel.ps1')) },
    @{ DocRule = '新建 issue 必须按模板填写（小节齐 + 有实质内容）'; CICheck = 'close-issues.yml issue-guard 作业（自检在 verify.yml，判据 = check-issue-template.ps1）'; ScriptExists = (Test-Path (Join-Path $Root 'tools\check-issue-template.ps1')) },
    @{ DocRule = '标签以 .github/labels.json 为单一事实源'; CICheck = 'prune.yml labels 作业 -Apply（对账 = B14）'; ScriptExists = (Test-Path (Join-Path $Root 'tools\sync-labels.ps1')) },
    @{ DocRule = '每个 issue 恰好一个优先级标签；PR 不打类型/优先级标签'; CICheck = 'audit-flywheel.ps1 B15/B17'; ScriptExists = (Test-Path (Join-Path $Root 'tools\audit-flywheel.ps1')) },
    @{ DocRule = '里程碑：批次型恰好一个、池型至多一个，命名 v<版本> <主题> / backlog <说明>'; CICheck = 'audit-flywheel.ps1 B16'; ScriptExists = (Test-Path (Join-Path $Root 'tools\audit-flywheel.ps1')) },
    @{ DocRule = '非 Draft PR 必须有评审信号；打回须在原分支返工'; CICheck = 'audit-flywheel.ps1 B17'; ScriptExists = (Test-Path (Join-Path $Root 'tools\audit-flywheel.ps1')) },
    @{ DocRule = '非 Draft PR 正文须含模板三节（关联 issue / 变更说明 / 自查清单）'; CICheck = 'audit-flywheel.ps1 B18'; ScriptExists = (Test-Path (Join-Path $Root 'tools\audit-flywheel.ps1')) },
    @{ DocRule = 'PR 与 issue 同款分类：一个类型 + 恰好一个优先级 + 归属里程碑'; CICheck = 'audit-flywheel.ps1 B20'; ScriptExists = (Test-Path (Join-Path $Root 'tools\audit-flywheel.ps1')) },
    @{ DocRule = 'PR 会话 token 消耗声明须含缓存命中/未命中/输出三字段'; CICheck = 'audit-flywheel.ps1 B19'; ScriptExists = (Test-Path (Join-Path $Root 'tools\audit-flywheel.ps1')) },
    @{ DocRule = '合并前置条件③：开放非 Draft PR 必须有 CI 记录（零记录 = 绕过门禁，#626）'; CICheck = 'audit-flywheel.ps1 B21'; ScriptExists = (Test-Path (Join-Path $Root 'tools\audit-flywheel.ps1')) }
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
# 仅在 CI 跑（GITHUB_ACTIONS）：本作业落 [self-hosted, Linux]（**非桌面** runner），属红线 12 的 CI 例外。
if ($env:GITHUB_ACTIONS -eq 'true') {
    & dotnet test (Join-Path $Root 'SideDesk.slnx') -c Debug --filter "Category=Integration" --nologo 2>&1 | Select-Object -Last 3 | Write-Host
    if ($LASTEXITCODE -ne 0) {
        $findings.Add("E2E 集成套件（Category=Integration）失败——长期无执行点的套件会腐烂，失败项须修或在用例内显式跳过环境依赖")
        # 复现入口指向 E2E 服务（红线 12 / #744）：不得建议本机直跑——那会拉起真实 SideDesk.exe 污染活桌面
        $suggestions.Add("经 E2E 服务复现：pwsh tools/invoke-e2e-service.ps1 -Suite All（禁止本机直跑，见 AGENTS.md 红线 12 / docs/workflow.md「E2E 测试执行」节）")
    } else {
        Write-Host "    E2E 冒烟通过"
    }
} else {
    Write-Host "    非 CI 环境跳过（红线 12：E2E 禁止本机跑，一律经 E2E 服务）"
}

# ---------------------------------------------------------------------------
Write-Host "=== [E] 成本审计（#375） ==="
# 判据单源：占用阈值与静态判据都写在 tools/check-cost.ps1 里，这里只负责**周期性地跑一次**。
# 为什么不能只靠 CI 门禁：#375 的静态判据看的是「文件写对没有」，而 3.64 GB 是**跑出来的状态**。
# #372 实测正是这样——每个 workflow 文件单看都没写错（门禁全绿），产物照样涨到超配额 7 倍。
# 只有周期性查实际占用才拦得住这一类；两者是同一件事的两半，缺一不可。
$costScript = Join-Path $Root 'tools\check-cost.ps1'
if (Test-Path $costScript) {
    # 隔离（#711）：子脚本的终止性错误会向上冒泡并终止本脚本——而摘要打印与 -CreateIssue 建单
    # 全在这一步之后，一炸就等于整份审计从未跑过（findings 与建单一起丢）。单点失败只准吃掉
    # [E] 这一段，绝不准吃掉整份报告。
    try {
        $costOut = & $costScript -Api 2>&1
        $costRc = $LASTEXITCODE
        $costOut | ForEach-Object { Write-Host "    $_" }
        if ($costRc -ne 0) {
            # 不再断言「一定越线」：check-cost.ps1 -Api 的 ERROR 也可能是清点不全（token 缺权限），
            # 具体是哪一条看上方输出，这里只负责把「这一段没过」如实登记。
            $findings.Add("成本审计（check-cost.ps1 -Api）报错——存储占用越线或清点不全（详见上方 [Api] 输出）；超额度会直接产生费用并冻结作业（#372）")
            $suggestions.Add("看明细：pwsh -File tools/check-cost.ps1 -Api；越线回收入口：手动触发 prune.yml")
        }
    } catch {
        $findings.Add(("成本审计（check-cost.ps1 -Api）抛异常中断：{0}——本次占用统计缺失，其余审计结论照常有效（#711）" -f $_.Exception.Message))
        $suggestions.Add("本地复现：pwsh -File tools/check-cost.ps1 -Api；见 #711")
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

# 自动建 issue（#537）：audit.yml 以 -CreateIssue 调用；同标题已开着则跳过（避免每周重复开单）
if ($CreateIssue -and $findings.Count -gt 0) {
    $title = "飞轮健康审计：$($findings.Count) 项缺口（weekly 自动）"
    # 判重必须按**前缀**而非全等：标题里带缺口数，每轮数字都在变（实测 17 / 13 / 11），
    # -eq 永远匹配不上，于是每推一次就多开一张单——2026-10-23 一天内开出 #825 / #827 两张重复单。
    # 语义要的是「已有一张开着的审计单就复用」，数字只是给标题看的。
    $existing = @(gh issue list --repo $Repo --state open --json title,number 2>$null | ConvertFrom-Json | Where-Object { $_.title -like '飞轮健康审计：*' } | ForEach-Object { $_.number })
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
