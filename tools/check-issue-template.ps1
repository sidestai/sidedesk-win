# =============================================================================
# check-issue-template.ps1 — 「新建 issue 必须选择模板」的判据（#582）
#
# 缺口：模板此前只是"摆着"——正文删光小节、只留占位符、或手写一篇自由格式，都没有
# 任何东西会红。Web 路径还有 config.yml 的 blank_issues_enabled:false 挡着，但本仓
# issue 绝大多数由 AI 会话以 `gh issue create --body` 建：gh 的 --template 与
# --body/--body-file **互斥**（实测 create.go：`--template` is not supported when
# using `--body` or `--body-file`），模板选择器一次都没走到过。这个洞由本脚本补。
#
# 判据三条，全部出自 .github/ISSUE_TEMPLATE/*.md 的 frontmatter required——**判据只写一份**，
# 模板加一节判据自动跟，不会出现"模板改了、校验没跟"的漂移：
#   [1] 正文必须包含**某个模板**的全部必需小节（标题文本包含即可，级别不限：
#       `## 复现步骤` 与 `### 复现步骤` 等价）
#   [2] 每个必需小节必须有**实质内容**。占位符（整行括注）、空复选框 `- [ ]`、空序号
#       `1.`、只有键没有值的 `- 版本：`、模板自带的 HTML 注释都不算——"小节标题还在、
#       底下全是空壳"是这套模板最常见的绕过形态，判据必须看得见它
#   [3] 命中模板后类型标签应齐全（一个都没有时自动补；有冲突的类型标签时留言提醒）
#
# 不达标：打 needs-template 标签 + 留言（指出缺哪几节）+ exit 1（issue 时间线上红灯可见）。
# 达标：撤 needs-template、按需补类型标签、有建议才留言——同一条评论按标记就地更新，
# 不刷屏（"每编辑一次多一条评论"会把真信号淹掉）。
#
# 豁免两条：
#   · 机器人作者（任何 *[bot]）——自动化建的 issue 有自己的结构（如审计 finding）
#   · 生效日（2026-10-10）之前创建的存量 issue——不追认，免得一次补跑把历史 issue
#     全打成 needs-template（与 audit-flywheel.ps1 B13「AI 协作声明」同一条纪律）
#
# 用法：
#   pwsh tools/check-issue-template.ps1 -IssueNumber 582           # 校验（会回写标签/评论）
#   pwsh tools/check-issue-template.ps1 -IssueNumber 582 -DryRun   # 只判不写
#   pwsh tools/check-issue-template.ps1 -BodyFile 草稿.md           # 离线自检：建 issue 前先判正文
#   pwsh tools/check-issue-template.ps1 -SelfTest                  # 自检（不联网）
# 前置：GH_TOKEN（CI 由 workflow 注入）；仓库取 GITHUB_REPOSITORY 或 -Repo
# 退出码：0=合规或豁免 / 1=不合规或执行出错——不静默吞失败，静默失败就是下一个 #109
# =============================================================================
param(
    [int]$IssueNumber = 0,
    [string]$Repo = '',
    [string]$BodyFile = '',
    [string]$Action = 'opened',
    [switch]$DryRun,
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
. (Join-Path $PSScriptRoot 'gh-invoke.ps1')

$TemplateDir = Join-Path $Root '.github\ISSUE_TEMPLATE'
$CommentMarker = '<!-- issue-template-guard -->'
$NeedsTemplateLabel = 'needs-template'
$RuleSince = [datetime]'2026-10-10'   # 生效日：此日之前创建的 issue 不追认

function Read-Utf8([string]$path) { [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) }

function Write-Summary([string]$line) {
    Write-Host $line
    if ($env:GITHUB_STEP_SUMMARY) {
        Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value $line -Encoding UTF8
    }
}

function Write-TempFile([string]$text) {
    $path = [System.IO.Path]::GetTempFileName()
    # 不写 BOM：gh 会把文件内容原样当正文，BOM 会变成 issue 开头的一个不可见字符
    [System.IO.File]::WriteAllText($path, $text, [System.Text.UTF8Encoding]::new($false))
    return $path
}

# ---------------------------------------------------------------------------
# 判据（纯函数，自检与主流程共用同一份）
# ---------------------------------------------------------------------------

# 模板 frontmatter 只认单行 key: value（模板就这么写）——**不做 YAML 解析**：
# 仓库既定立场是「不要用 PowerShell 写 YAML 解析器」（ADR-0017 §快道）。
function Get-FrontmatterValue([string]$frontmatter, [string]$key) {
    foreach ($line in @($frontmatter -split "`r?`n")) {
        $m = [regex]::Match($line, '^\s*' + [regex]::Escape($key) + '\s*:\s*(.+?)\s*$')
        if ($m.Success) { return $m.Groups[1].Value }
    }
    return ''
}

function ConvertTo-StringList([string]$value) {
    if ([string]::IsNullOrWhiteSpace($value)) { return @() }
    $v = $value.Trim()
    if ($v.StartsWith('[')) {
        try { return @($v | ConvertFrom-Json) } catch { return @() }
    }
    return @(@($v -split ',') | ForEach-Object { $_.Trim() } | Where-Object { $_ })
}

function Get-TemplateSpecs {
    $specs = @()
    foreach ($f in @(Get-ChildItem -LiteralPath $TemplateDir -Filter '*.md' | Sort-Object Name)) {
        $text = Read-Utf8 $f.FullName
        $fm = ''
        $m = [regex]::Match($text, "(?s)\A\s*---\s*\r?\n(.*?)\r?\n---")
        if ($m.Success) { $fm = $m.Groups[1].Value }
        $specs += [pscustomobject]@{
            File     = $f.Name
            Name     = (Get-FrontmatterValue $fm 'name')
            Labels   = @(ConvertTo-StringList (Get-FrontmatterValue $fm 'labels'))
            Required = @(ConvertTo-StringList (Get-FrontmatterValue $fm 'required'))
        }
    }
    return ,$specs
}

# HTML 注释整块（可跨行）替换为空白行——保持行数不变（小节边界按行号切，不能挪动行）。
# 为什么必须去掉：注释里的说明文字（"（必填：…）"之类）会被算成小节内容，成为新的绕过口。
function Remove-HtmlComments([string]$text) {
    $out = @()
    $inComment = $false
    foreach ($line in @($text -split "`r?`n")) {
        if ($inComment) {
            $out += ''
            if ($line -match '-->') { $inComment = $false }
            continue
        }
        if ($line -match '<!--') {
            $out += ''
            if ($line -notmatch '-->') { $inComment = $true }
            continue
        }
        $out += $line
    }
    return ($out -join "`n")
}

# 找小节内容行；未命中标题返回 $null（与"命中但空"区分开——两种缺口的说法不同）
function Get-SectionContent([string]$body, [string]$title) {
    $lines = @($body -split "`r?`n")
    $start = -1
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $h = [regex]::Match($lines[$i], '^\s{0,3}#{1,6}\s+(.+?)\s*$')
        if (-not $h.Success) { continue }
        if ($h.Groups[1].Value -like "*$title*") { $start = $i; break }
    }
    if ($start -lt 0) { return $null }
    $content = @()
    for ($i = $start + 1; $i -lt $lines.Count; $i++) {
        if ([regex]::IsMatch($lines[$i], '^\s{0,3}#{1,6}\s+\S')) { break }
        $content += $lines[$i]
    }
    return ,$content
}

function Test-SubstantiveLine([string]$line) {
    $t = $line.Trim()
    if (-not $t) { return $false }
    if ($t.StartsWith('（') -or $t.StartsWith('(')) { return $false }          # 整行括注 = 占位符
    if ($t.StartsWith('<')) { return $false }                                  # 占位标签 <...>
    if ($t -match '^[-*]\s*\[[ xX]\]\s*$') { return $false }                    # 空复选框
    if ($t -match '^\d+[.、)]\s*$') { return $false }                           # 空序号
    # 以冒号结尾 = 只有键没有值（`- 版本：` / `- 模型：` / `日志：`）。
    # 判据取"行尾是冒号"而不是"键名不含空格"：`- 版本（设置-关于 / app.log 首行）：`
    # 这类带括注的键会被后一种写法漏掉（自检抓到的第二条）。
    if ($t -match '[:：]\s*$') { return $false }
    return $true
}

function Get-TemplateGap([string]$body, [object]$spec) {
    $problems = @()
    foreach ($title in @($spec.Required)) {
        $content = Get-SectionContent $body $title
        if ($null -eq $content) {
            $problems += "缺小节「$title」"
            continue
        }
        $hasSubstance = $false
        foreach ($line in @($content)) {
            if (Test-SubstantiveLine $line) { $hasSubstance = $true; break }
        }
        if (-not $hasSubstance) { $problems += "小节「$title」没有实质内容（占位符/空项不算填）" }
    }
    return ,$problems
}

function Get-TemplateVerdict([string]$rawBody, [object[]]$specs) {
    $body = Remove-HtmlComments $rawBody
    $rows = @()
    foreach ($spec in @($specs)) {
        # 不加 @()：Get-TemplateGap 用 `return ,$problems` 防展开，再套一层 @() 会变成
        # 「数组里装数组」——.Count 恒为 1，缺口数全被吃掉（自检抓到的正是这一条）
        $problems = Get-TemplateGap $body $spec
        $rows += [pscustomobject]@{ Spec = $spec; Problems = $problems }
    }
    $matched = @($rows | Where-Object { @($_.Problems).Count -eq 0 })
    return [pscustomobject]@{ Body = $body; Rows = $rows; Matched = $matched }
}

# 命中多个模板时选最优：先看已有标签指向谁，再看必需小节多的（更具体），最后按文件名定序
function Select-BestSpec([object[]]$specs, [string[]]$presentLabels) {
    $scored = @()
    foreach ($spec in @($specs)) {
        $hit = 0
        foreach ($l in @($spec.Labels)) { if ($presentLabels -contains $l) { $hit = 1 } }
        $scored += [pscustomobject]@{ Spec = $spec; LabelHit = $hit; Weight = @($spec.Required).Count }
    }
    $sorted = @($scored | Sort-Object -Property @{ Expression = 'LabelHit'; Descending = $true },
                                               @{ Expression = 'Weight'; Descending = $true },
                                               @{ Expression = { $_.Spec.File }; Descending = $false })
    return $sorted[0].Spec
}

function Format-ProblemTable([object[]]$rows) {
    $lines = @('| 模板 | 还缺什么 |', '|---|---|')
    foreach ($r in @($rows)) {
        if (@($r.Problems).Count -eq 0) { continue }
        $lines += ('| {0}（{1}） | {2} |' -f $r.Spec.Name, $r.Spec.File, (@($r.Problems) -join '；'))
    }
    return ($lines -join "`n")
}

# 机器标记评论的定位：正文**以 marker 开头**（用 startswith 而非 contains——contains 会命中
# 引用这条留言的其他评论，于是"更新"变成"改错人"）
function Get-GuardCommentId([string]$repo, [int]$issueNumber) {
    $jq = '.[] | select(.body | startswith("' + $CommentMarker + '")) | .id'
    $raw = Invoke-Gh @('api', "repos/$repo/issues/$issueNumber/comments?per_page=100", '--jq', $jq)
    if (-not $raw) { return '' }
    $first = @(@($raw -split "`n") | Where-Object { $_.Trim() })[0]
    if (-not $first) { return '' }
    return "$first".Trim()
}

# 写留言：已有标记评论就**就地更新**（Action=edited 也走这条），没有才新建。
# 用临时文件而不是命令行参数：多行中文正文在 PS 5.1 的命令行上传会踩引号与编码两层坑。
function Write-GuardComment([string]$repo, [int]$issueNumber, [string]$body, [bool]$dryRun, [string]$commentId = '') {
    if ($dryRun) { Write-Host '    （dry-run：不写评论）'; return }
    if ($commentId) {
        $path = Write-TempFile (@{ body = $body } | ConvertTo-Json -Depth 3)
        $r = Invoke-Gh @('api', '-X', 'PATCH', "repos/$repo/issues/comments/$commentId", '--input', $path)
        Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
        if (-not $r) { Write-Host "::warning::更新 issue 校验留言失败（comment $commentId）" }
        return
    }
    $path = Write-TempFile $body
    $r = Invoke-Gh @('issue', 'comment', "$issueNumber", '--repo', $repo, '--body-file', $path)
    Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
    if (-not $r) { Write-Host '::warning::发布 issue 校验留言失败' }
}

# ---------------------------------------------------------------------------
# 自检：固定用例，不联网。判据（尤其"什么叫填了"）是"写坏了看不出来"的一类——
# 松一格的表现恰好是"今天没有不合规的 issue"，与真的合规外观相同。
# ---------------------------------------------------------------------------
if ($SelfTest) {
    $specs = Get-TemplateSpecs
    $fail = @()

    if (@($specs).Count -lt 4) { $fail += "模板不足 4 个（实得 $(@($specs).Count) 个）——模板缺失时判据会整体失效" }
    foreach ($s in @($specs)) {
        if (@($s.Required).Count -eq 0) { $fail += "模板 $($s.File) 没有 required 清单——判据无据可依" }
        if (@($s.Labels).Count -eq 0) { $fail += "模板 $($s.File) 没有 labels——类型标签无从自动补" }
    }

    # 正文夹具用单引号 here-string：不插值、不转义，可原样放 Markdown
    $okBug = @'
## 要解决的问题

导出便签为 Markdown 时，中文文件名变成乱码。

## 复现步骤

1. 打开便签，标题写「测试」
2. 右键 → 导出为 Markdown
3. 看文件名

## 期望行为

文件名应为「测试.md」。

## 实际行为（含日志/截图）

得到 `%E6%B5%8B%E8%AF%95.md`。app.log 见附件。

## 环境

- 版本（设置-关于 / app.log 首行）：1.2.3
- 系统：Windows 11 24H2

## AI 协作声明

- 模型：Claude Sonnet 5
- AI 工具：Claude Code
'@

    $gapped = $okBug -replace '## 复现步骤', '## 重现方式'            # 标题改名 → 视为缺小节
    $emptySection = @'
## 要解决的问题

（一句话说清：什么场景下出了什么错）

## 复现步骤

1.
2.

## 期望行为

## 实际行为（含日志/截图）

## 环境

- 版本（设置-关于 / app.log 首行）：
- 系统：

## AI 协作声明

- 模型：
- AI 工具：
'@
    $emptyBoxes = @'
## 要解决的问题

数据看板刷新太慢，需要并行取数。

## 方案设想

把串行 fetch 改成 Promise.all，失败项单独重试。

## 验收标准

- [ ]
- [ ]

## AI 协作声明

- 模型：GPT-5
- AI 工具：Cursor

## 参考

https://example.invalid
'@
    $commentOnly = @'
<!-- 模板：缺陷报告 -->

## 要解决的问题
<!-- 待补 -->

## 复现步骤
<!-- 待补 -->

## 期望行为
<!-- 待补 -->

## 实际行为（含日志/截图）
<!-- 待补 -->

## 环境
<!-- 待补 -->

## AI 协作声明
<!-- 待补 -->
'@
    # 负向对照：三级标题、小节标题带括注，都算命中（判据不该只认模板原文的一字不差）
    $altLevel = $okBug -replace '## 复现步骤', '### 复现步骤' -replace '## 环境', '## 环境信息'

    $cases = @(
        @{ Name = '合规缺陷报告';        Body = $okBug;                       ExpectSpec = 'bug.md';      ExpectProblems = 0 },
        @{ Name = '小节标题改名（=缺失）'; Body = $gapped;                    ExpectSpec = $null;         ExpectProblems = 1 },
        @{ Name = '小节全是占位符';       Body = $emptySection;               ExpectSpec = $null;         ExpectProblems = 6 },
        @{ Name = '验收标准只有空复选框';  Body = $emptyBoxes;                 ExpectSpec = $null;         ExpectProblems = 1 },
        @{ Name = '只有标题与注释';       Body = $commentOnly;                ExpectSpec = $null;         ExpectProblems = 6 },
        @{ Name = '标题级别与小节括注';   Body = $altLevel;                   ExpectSpec = 'bug.md';      ExpectProblems = 0 },
        @{ Name = '空正文';              Body = '';                          ExpectSpec = $null;         ExpectProblems = 6 }
    )

    foreach ($c in $cases) {
        $v = Get-TemplateVerdict $c.Body $specs
        if ($c.ExpectSpec) {
            $hit = @($v.Matched | Where-Object { $_.Spec.File -eq $c.ExpectSpec })
            if ($hit.Count -eq 0) { $fail += "「$($c.Name)」应命中 $($c.ExpectSpec)，实得命中 [$(@($v.Matched | ForEach-Object { $_.Spec.File }) -join ',')]" }
        } else {
            if (@($v.Matched).Count -gt 0) { $fail += "「$($c.Name)」不该命中任何模板，实得 [$(@($v.Matched | ForEach-Object { $_.Spec.File }) -join ',')]" }
        }
        if ($c.ExpectProblems -gt 0) {
            $anyWithProblems = @($v.Rows | Where-Object { @($_.Problems).Count -eq $c.ExpectProblems })
            if ($anyWithProblems.Count -eq 0) {
                $sizes = (@($v.Rows | ForEach-Object { "$($_.Spec.File)=$(@($_.Problems).Count)" }) -join ' ')
                $fail += "「$($c.Name)」应有模板报出 $($c.ExpectProblems) 个缺口，实得（$sizes）"
            }
        }
    }

    # 选优函数：命中多个模板时，已有标签指向谁就选谁
    $pick = Select-BestSpec @($specs | Where-Object { $_.File -in @('bug.md', 'feature.md') }) @('enhancement')
    if ($pick.File -ne 'feature.md') { $fail += "选优函数应据已有标签选中 feature.md，实得 $($pick.File)" }
    $pick2 = Select-BestSpec @($specs | Where-Object { $_.File -in @('bug.md', 'feature.md') }) @()
    if ($pick2.File -ne 'bug.md') { $fail += "无标签时应按必需小节多的选，实得 $($pick2.File)" }

    # 形状断言：合规路径拿的是命中行（{Spec, Problems}），选优要吃的是行里的 Spec——
    # 这条防的是"把行对象当模板传"（模板名/类型标签会静默变空，实测踩过一次）
    $vOk = Get-TemplateVerdict $okBug $specs
    if (@($vOk.Matched).Count -ne 1) {
        $fail += "合规正文应命中 1 个模板，实得 $(@($vOk.Matched).Count)"
    } elseif (-not "$($vOk.Matched[0].Spec.Name)" -or @($vOk.Matched[0].Spec.Labels).Count -eq 0) {
        $fail += "命中行的 Spec 缺 name/labels（选优函数会拿不到模板名与类型标签）"
    }

    if ($fail.Count -gt 0) {
        Write-Host "自检失败：$($fail.Count) 项不符" -ForegroundColor Red
        foreach ($f in $fail) { Write-Host "  - $f" -ForegroundColor Red }
        exit 1
    }
    Write-Host "自检通过：$($cases.Count) 个正文用例 + 模板清单 + 选优函数（共 $(@($specs).Count) 个模板）"
    exit 0
}

# ---------------------------------------------------------------------------
# 主流程
# ---------------------------------------------------------------------------
$specs = Get-TemplateSpecs
if (@($specs).Count -eq 0) {
    Write-Host '::error::未找到任何 issue 模板（.github/ISSUE_TEMPLATE/*.md）——判据缺失，不能静默放行'
    exit 1
}

# 离线模式：建 issue 前先判一段正文，只输出结论不做任何写入
if ($BodyFile) {
    if (-not (Test-Path -LiteralPath $BodyFile)) {
        Write-Host "::error::正文文件不存在：$BodyFile"
        exit 1
    }
    $v = Get-TemplateVerdict (Read-Utf8 (Resolve-Path -LiteralPath $BodyFile).Path) $specs
    if (@($v.Matched).Count -gt 0) {
        Write-Host "合规：命中模板「$($v.Matched[0].Spec.Name)」（$(@($v.Matched | ForEach-Object { $_.Spec.File }) -join ', ')）"
        exit 0
    }
    Write-Host '不合规：正文未命中任何模板'
    Write-Host (Format-ProblemTable $v.Rows)
    exit 1
}

if ($IssueNumber -le 0) {
    Write-Host '::error::未提供 issue 编号（-IssueNumber）或正文文件（-BodyFile）——无可校验对象'
    exit 1
}
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
    Write-Host '::error::未找到 gh CLI，无法校验 issue 模板'
    exit 1
}
if (-not $Repo) {
    $Repo = if ($env:GITHUB_REPOSITORY) { $env:GITHUB_REPOSITORY } else { 'gozhhu/sidedesk-win' }
}

Write-Summary "### issue 模板校验（#$IssueNumber，事件 $Action）"
Write-Summary ''

$json = Invoke-Gh @('issue', 'view', "$IssueNumber", '--repo', $Repo, '--json', 'number,state,body,labels,author,createdAt')
if (-not $json) {
    Write-Host "::error::读取 issue #$IssueNumber 失败（gh 重试后仍无输出）"
    exit 1
}
$issue = $json | ConvertFrom-Json

if ("$($issue.state)" -ne 'OPEN') {
    Write-Summary "- #$IssueNumber 状态 $($issue.state)（非 open）——跳过"
    exit 0
}

$authorLogin = ''
if ($issue.author -and $issue.author.login) { $authorLogin = "$($issue.author.login)" }
if ($authorLogin.EndsWith('[bot]')) {
    Write-Summary "- 作者 $authorLogin 是机器人——豁免（自动化建的 issue 有自己的结构）"
    exit 0
}

$createdAt = $null
if ($issue.createdAt) { try { $createdAt = [datetime]$issue.createdAt } catch { $createdAt = $null } }
if ($createdAt -and $createdAt.Date -lt $RuleSince.Date) {
    Write-Summary "- #$IssueNumber 创建于 $($createdAt.ToString('yyyy-MM-dd'))，早于本规则生效日 $($RuleSince.ToString('yyyy-MM-dd'))——存量豁免（不追认）"
    exit 0
}

$presentLabels = @()
if ($issue.labels) { $presentLabels = @($issue.labels | ForEach-Object { "$($_.name)" }) }
$v = Get-TemplateVerdict ([string]$issue.body) $specs

if (@($v.Matched).Count -eq 0) {
    # ---- 不合规：标签 + 留言 + 红灯 ----
    $dryTag = ''
    if ($DryRun) { $dryTag = '（dry-run，未执行）' }
    if ($presentLabels -notcontains $NeedsTemplateLabel) {
        if (-not $DryRun) { Invoke-Gh @('issue', 'edit', "$IssueNumber", '--repo', $Repo, '--add-label', $NeedsTemplateLabel) | Out-Null }
        Write-Summary "- 打标签 $NeedsTemplateLabel$dryTag"
    }
    # 评论正文一律用**单引号** here-string + 占位符替换：双引号里反引号是转义字符，
    # Markdown 的行内代码（`…`）会被它吞掉；这里的正文要能原样贴到 GitHub 上。
    $tmpl = @'
{{MARKER}}
⚠️ 本 issue 未按任何模板填写（机器校验，判据与用法见 `docs/workflow.md`「issue 模板与标签规范」节）。

判据是：正文必须包含**某个模板的全部必需小节**，且每个小节有实质内容——整行占位符 `（…）`、
空复选框 `- [ ]`、空序号 `1.`、只有键没有值的 `- 版本：`、以及模板自带的 HTML 注释都不算填。

{{TABLE}}

补齐方式：编辑本 issue 正文，照着上表把缺的小节标题与内容补上（模板原文在 `.github/ISSUE_TEMPLATE/`）。
**编辑即触发复检**：通过后 {{LABEL}} 标签与这条留言会自动撤销，无需手工处理。
AI 会话建 issue 前可先离线自检：`pwsh tools/check-issue-template.ps1 -BodyFile <草稿.md>`。

（本评论是本校验的机器标记，请勿手工删除——删掉它会让复检重新生成一条。）
'@
    $body = $tmpl.Replace('{{MARKER}}', $CommentMarker).Replace('{{TABLE}}', (Format-ProblemTable $v.Rows)).Replace('{{LABEL}}', $NeedsTemplateLabel)
    Write-GuardComment $Repo $IssueNumber $body $DryRun
    Write-Summary ''
    Write-Summary "结论：**不合规**——正文未命中任何模板（$( @($v.Rows | ForEach-Object { "$($_.Spec.Name):$(@($_.Problems).Count) 处缺口" }) -join '，')）"
    Write-Host '::error::issue 正文未按任何模板填写（见 issue 上的校验留言）'
    exit 1
}

# ---- 合规 ----
# 注意入参是**模板对象**（$spec），不是 Get-TemplateVerdict 返回的行对象（含 Problems 的那种）：
# 传错的表现是"命中了却报不出模板名、类型标签也取不到"（DryRun 实测踩过），故自检里对
# 行对象的形状加了断言。
$best = Select-BestSpec @($v.Matched | ForEach-Object { $_.Spec }) $presentLabels
$typeLabels = @($specs | ForEach-Object { @($_.Labels) } | Sort-Object -Unique)
$nits = @()

if ($presentLabels -contains $NeedsTemplateLabel) {
    if (-not $DryRun) { Invoke-Gh @('issue', 'edit', "$IssueNumber", '--repo', $Repo, '--remove-label', $NeedsTemplateLabel) | Out-Null }
    Write-Summary "- 撤标签 $NeedsTemplateLabel（缺口已补齐）"
}

$presentType = @($presentLabels | Where-Object { $typeLabels -contains $_ })
if ($presentType.Count -eq 0) {
    if (@($best.Labels).Count -gt 0) {
        if (-not $DryRun) { Invoke-Gh @('issue', 'edit', "$IssueNumber", '--repo', $Repo, '--add-label', (@($best.Labels) -join ',')) | Out-Null }
        Write-Summary "- 类型标签缺失 → 补 $(@($best.Labels) -join ', ')（模板本该自带；gh 的 --body 路径不会自动带标签）"
    }
} else {
    $conflict = @($presentType | Where-Object { @($best.Labels) -notcontains $_ })
    if ($conflict.Count -gt 0) {
        $nits += "类型标签与命中的模板不一致：现有 $(@($presentType) -join '、')，模板「$($best.Name)」对应 $(@($best.Labels) -join '、')——请保留正确的那一个"
    }
}

if (@($presentLabels | Where-Object { $_ -match '^P[0-3]$' }).Count -eq 0) {
    $nits += '缺优先级标签（P0~P3 恰好一个）：P0 致命 / P1 重要 / P2 改进 / P3 低'
}
if (($presentLabels -contains 'deferred') -and ($v.Body -notmatch '解锁条件')) {
    $nits += '标了 deferred 却找不到「解锁条件」——显式延后必须写清什么条件满足后解锁（标签体系硬规则）'
}

$commentId = Get-GuardCommentId $Repo $IssueNumber
if ($nits.Count -gt 0) {
    $tmpl = @'
{{MARKER}}
✅ 正文已符合模板「{{NAME}}」的必需小节要求。

还有建议（不影响本 issue 成立，补齐后本条自动更新）：
{{NITS}}
'@
    $text = $tmpl.Replace('{{MARKER}}', $CommentMarker).Replace('{{NAME}}', "$($best.Name)").Replace('{{NITS}}', (@($nits | ForEach-Object { "- $_" }) -join "`n"))
    Write-GuardComment $Repo $IssueNumber $text $DryRun $commentId
    Write-Summary ''
    Write-Summary "结论：**合规**（模板「$($best.Name)」）；建议 $($nits.Count) 条"
} elseif ($commentId) {
    $tmpl = @'
{{MARKER}}
✅ 已符合模板「{{NAME}}」的必需小节要求（缺口已补齐）。
'@
    $text = $tmpl.Replace('{{MARKER}}', $CommentMarker).Replace('{{NAME}}', "$($best.Name)")
    Write-GuardComment $Repo $IssueNumber $text $DryRun $commentId
    Write-Summary "结论：**合规**（模板「$($best.Name)」），历史缺口已补齐"
} else {
    Write-Summary "结论：**合规**（模板「$($best.Name)」），无待办"
}
exit 0
