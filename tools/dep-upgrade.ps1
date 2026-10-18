# =============================================================================
# dep-upgrade.ps1 — 依赖升级检测与升级 PR（#426）
#
# 为什么需要它：Dependabot 的 version updates 每包一 PR、正文只有版本号，**不解释
# 破坏性变更**——「这个包升上去会不会炸」的判断全推给人。本脚本补的正是这一半：
# 改版本号的同时，给出一张「当前 → 目标 + 逐包变更说明」的表，用一个滚动 PR
# 承载全部升级（不是每包一 PR，避免把审查队列顶爆，见 docs/workflow.md 队列深度）。
#
# 分工（#426 的结论是「补」而非「替」）：
#   · 安全告警      —— 仍归 Dependabot alerts（GitHub 侧解析器 + 安全库，免费）
#   · nuget / npm 版本升级 —— 本脚本（由 .github/workflows/dep-upgrade.yml 驱动，#611 拆文件前在 weekly.yml 里）
#   · Actions 版本升级     —— 仍归 .github/dependabot.yml 的 github-actions 段
#     （本脚本只覆盖 nuget/npm，两条链的重叠面为零，故不冲突）
#
# 覆盖面与 Dependabot 原配置逐项对齐（src/SideDesk + plugins/SystemCleaner +
# tests/SideDesk.Tests 的 nuget，gateway 的 npm）——改由本脚本接管后不掉覆盖面。
#
# ⚠️ 两条外部前置（都不是本脚本能自证的，写在这里防「静默失效」）：
#   ① 开出来的 PR 要能跑 CI。用 GITHUB_TOKEN 建的 PR **不会触发 pull_request 工作流**
#      （GitHub 限制：GITHUB_TOKEN 引发的事件不建新 run，workflow_dispatch 除外），
#      于是 PR 上一条 check 都没有 —— 按 docs/workflow.md「合并前置条件」这属于
#      「有 CI 记录」缺失，不能合。两条出路：配置 secret `DEP_PR_TOKEN`（细粒度 PAT：
#      contents + pull-requests 写），或落到本脚本的兜底（用 GITHUB_TOKEN 建 PR 后
#      主动 dispatch 一次验证链（verify.yml + package.yml），让 check 落在同一个 commit 上）。
#   ② 变更说明靠模型生成，凭据走 secret `DEP_AI_API_KEY`（可选 var：DEP_AI_BASE_URL
#      / DEP_AI_MODEL）。**缺凭据不是失败**：降级为「版本变化表 + 各包变更记录链接」，
#      并在正文里显式写明降级原因——不能把「没生成」伪装成「没有破坏性变更」。
#
# 用法：
#   powershell -ExecutionPolicy Bypass -File tools/dep-upgrade.ps1            # 只检测并打印（默认不落盘、不建分支、不开 PR）
#   powershell -ExecutionPolicy Bypass -File tools/dep-upgrade.ps1 -Apply     # 检测 + 改写依赖文件 + 推送滚动分支 + 开/更新 PR
#   powershell -ExecutionPolicy Bypass -File tools/dep-upgrade.ps1 -SelfTest  # 阳性对照（纯内存夹具，不联网）
#
# 退出码：0 = 检测完成（有更新/无更新都算成功）；1 = 检测本身失败或 -Apply 出错
# =============================================================================
param(
    [switch]$SelfTest,
    [switch]$Apply,
    [string]$RepoRoot
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
# 自托管节点的 Windows PowerShell 5.1 默认可能还停在 TLS 1.0，直连 nuget.org /
# registry.npmjs.org / 模型端点都会握不上（表现为「检测不到更新」而不是报错——最坏的那种失败）
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

# ---------- 常量（判据集中在此，便于评审） ----------
$Branch = 'chore/dep-upgrade'          # 滚动分支：固定名，一周覆盖一次，不铺分支
$TrackingIssue = 426                   # PR 正文的关联锚点（「关联 #N」= 引用不承诺关闭）

# 覆盖面与 .github/dependabot.yml 原 nuget 段逐项对齐
$NugetProjects = @(
    'src/SideDesk/SideDesk.csproj',
    'plugins/SystemCleaner/SystemCleaner.csproj',
    'tests/SideDesk.Tests/SideDesk.Tests.csproj'
)
$NpmDir = 'gateway'                    # 原 dependabot 未覆盖 gateway（npm 侧新补，非替换）

$AiBaseUrl = if ($env:DEP_AI_BASE_URL) { $env:DEP_AI_BASE_URL } else { 'https://api.deepseek.com' }
$AiModel = if ($env:DEP_AI_MODEL) { $env:DEP_AI_MODEL } else { 'deepseek-flash' }

if (-not $RepoRoot) { $RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path }

# ---------- 文本读写（保 BOM：csproj 带 BOM，5.1 读无 BOM 中文脚本会按 GBK 解析） ----------
function Test-HasBom([string]$path) {
    $b = [System.IO.File]::ReadAllBytes($path)
    return ($b.Length -ge 3 -and $b[0] -eq 0xEF -and $b[1] -eq 0xBB -and $b[2] -eq 0xBF)
}
function Read-Text([string]$path) {
    $b = [System.IO.File]::ReadAllBytes($path)
    if ($b.Length -ge 3 -and $b[0] -eq 0xEF -and $b[1] -eq 0xBB -and $b[2] -eq 0xBF) {
        return [System.Text.Encoding]::UTF8.GetString($b, 3, $b.Length - 3)
    }
    return [System.Text.Encoding]::UTF8.GetString($b)
}
function Write-Text([string]$path, [string]$text, [bool]$withBom) {
    $enc = New-Object System.Text.UTF8Encoding($withBom)
    [System.IO.File]::WriteAllText($path, $text, $enc)
}

# ---------- 版本判据 ----------
# 版本号不止三段（ChromeProtocol.Domains 用 2.1.1.1367902），也不止数字（0.1.0-alpha），
# 且必须**按数字比较**（1.9 < 1.10，字符串比较会判反 —— 这正是本脚本要自检的那类洞）。
function Get-SemVerParts([string]$v) {
    if ([string]::IsNullOrWhiteSpace($v)) { return $null }
    $s = $v.Trim()
    $pre = ''
    $i = $s.IndexOf('+'); if ($i -ge 0) { $s = $s.Substring(0, $i) }
    $i = $s.IndexOf('-'); if ($i -ge 0) { $pre = $s.Substring($i + 1); $s = $s.Substring(0, $i) }
    $nums = @()
    foreach ($p in ($s -split '\.')) {
        $n = 0
        if (-not [int]::TryParse($p, [ref]$n)) { return $null }
        $nums += $n
    }
    while ($nums.Count -lt 3) { $nums += 0 }
    $extra = ''
    if ($nums.Count -gt 3) { $extra = (($nums[3..($nums.Count - 1)]) -join '.') }
    return [pscustomobject]@{
        Major = $nums[0]; Minor = $nums[1]; Patch = $nums[2]; Extra = $extra; Prerelease = $pre
    }
}

function Compare-SemVer([string]$a, [string]$b) {
    $pa = Get-SemVerParts $a; $pb = Get-SemVerParts $b
    if ($null -eq $pa -or $null -eq $pb) { return 0 }   # 不可比 → 视为相等，上层跳过
    foreach ($f in @('Major', 'Minor', 'Patch')) {
        if ($pa.$f -ne $pb.$f) { if ($pa.$f -lt $pb.$f) { return -1 } else { return 1 } }
    }
    if ($pa.Prerelease -ne $pb.Prerelease) {
        if ($pa.Prerelease -eq '') { return 1 }         # 正式版 > 预发布版
        if ($pb.Prerelease -eq '') { return -1 }
        return [string]::CompareOrdinal($pa.Prerelease, $pb.Prerelease)
    }
    if ($pa.Extra -ne $pb.Extra) {
        $na = 0; $nb = 0
        if ([int]::TryParse($pa.Extra, [ref]$na) -and [int]::TryParse($pb.Extra, [ref]$nb)) {
            if ($na -lt $nb) { return -1 } elseif ($na -gt $nb) { return 1 } else { return 0 }
        }
        return [string]::CompareOrdinal($pa.Extra, $pb.Extra)
    }
    return 0
}

function Get-UpdateClass([string]$cur, [string]$latest) {
    $c = Get-SemVerParts $cur; $l = Get-SemVerParts $latest
    if ($null -eq $c -or $null -eq $l) { return 'unknown' }
    if ($l.Major -ne $c.Major) { return 'major' }
    if ($l.Minor -ne $c.Minor) { return 'minor' }
    if ($l.Patch -ne $c.Patch) { return 'patch' }
    return 'other'
}

# 0.x 期没有 semver 的兼容性承诺：次版本号照样可以破坏（Gradle 式「0.x 一律当破坏性」）
function Test-BreakingCandidate($entry) {
    if ($entry.Class -eq 'major') { return $true }
    $c = Get-SemVerParts $entry.Current
    if ($null -ne $c -and $c.Major -eq 0 -and $entry.Class -ne 'patch') { return $true }
    return $false
}

# ---------- 检测：NuGet ----------
# 解析单独成函数（纯函数、可夹具），因为 dotnet 有个恶心的行为：**还原失败时它依然
# 打合法 JSON 且退出码 0**，内容是 { "problems": [ { "level": "error", ... } ] } ——
# 直接找 projects/topLevelPackages 会一无所获，把「检测失败」读成「没有更新」。
function Parse-NugetOutdatedJson([string]$rel, [string]$raw) {
    $entries = @(); $problems = @()
    $s = $raw.IndexOf('{'); $e = $raw.LastIndexOf('}')
    if ($s -lt 0 -or $e -le $s) { $problems += "$rel 未返回 JSON（dotnet 失败或 SDK 不支持 --format json）"; return [pscustomobject]@{ Entries = $entries; Problems = $problems } }
    $doc = $null
    try { $doc = ($raw.Substring($s, $e - $s + 1) | ConvertFrom-Json) } catch { $problems += "$rel JSON 解析失败：$($_.Exception.Message)"; return [pscustomobject]@{ Entries = $entries; Problems = $problems } }

    $errs = @()
    if ($doc.PSObject.Properties['problems']) {
        foreach ($pb in @($doc.problems)) { if ($pb -and $pb.level -eq 'error') { $errs += [string]$pb.text } }
    }
    if ($errs.Count -gt 0) {
        $problems += ("$rel 还原/检测失败（dotnet 仍以退出码 0 返回，须显式读 problems）：" + (($errs | Select-Object -First 2) -join ' / '))
        return [pscustomobject]@{ Entries = $entries; Problems = $problems }
    }
    if (-not $doc.PSObject.Properties['projects'] -or @($doc.projects).Count -eq 0) {
        $problems += "$rel 未返回任何工程数据（检测不完整，不能当作「无更新」）"
        return [pscustomobject]@{ Entries = $entries; Problems = $problems }
    }

    foreach ($p in @($doc.projects)) {
        foreach ($fw in @($p.frameworks)) {
            foreach ($pk in @($fw.topLevelPackages)) {
                if ($null -eq $pk) { continue }
                $cur = $pk.resolvedVersion; if (-not $cur) { $cur = $pk.requestedVersion }
                $latest = $pk.latestVersion
                if (-not $latest -or -not $cur) { continue }
                if ((Compare-SemVer $cur $latest) -ge 0) { continue }
                $entries += [pscustomobject]@{
                    Ecosystem = 'nuget'; Id = $pk.id; Current = $cur; Latest = $latest
                    Class = (Get-UpdateClass $cur $latest); Owner = $rel
                    File = $null   # 调用方按 rel 补绝对路径
                    NotesUrl = "https://www.nuget.org/packages/$($pk.id)/$latest"
                }
            }
        }
    }
    return [pscustomobject]@{ Entries = $entries; Problems = $problems }
}

function Get-NugetOutdated([string]$root) {
    $found = @(); $problems = @()
    # EnableWindowsTargeting：本工程是 WPF/win-x64，在 Linux 上还原会 NETSDK1100 直接失败
    # （CI 的 build 作业同样开它做交叉编译）。Windows 节点上开不开都一样，带上它换来
    # 「同一脚本两侧都能实跑」——本地就能验证这条链，不必等排到 Windows 节点。
    # 只能走环境变量：`dotnet list package` 不认 -p: 形式的 MSBuild 属性（实测「未识别命令或参数」），
    # 而 MSBuild 会把同名环境变量读作属性。
    $prevEwt = $env:EnableWindowsTargeting
    $env:EnableWindowsTargeting = 'true'
    foreach ($rel in $NugetProjects) {
        $proj = Join-Path $root $rel
        if (-not (Test-Path $proj)) { $problems += "工程不存在：$rel"; continue }
        # 5.1 下 $ErrorActionPreference='Stop' 遇到原生命令的 stderr 会抛 NativeCommandError——
        # 而 MSBuild 的进度与警告都走 stderr，故本步临时降级为 Continue，只认 stderr 内容。
        $raw = ''
        $prev = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        try { $raw = (& dotnet list $proj package --outdated --format json 2>&1 | Out-String) } catch {
            $problems += "$rel 检测失败：$($_.Exception.Message)"
        } finally { $ErrorActionPreference = $prev }
        if ([string]::IsNullOrWhiteSpace($raw)) { continue }
        $r = Parse-NugetOutdatedJson $rel $raw
        foreach ($en in @($r.Entries)) { $en.File = $proj; $found += $en }
        $problems += @($r.Problems)
    }
    if ($null -eq $prevEwt) { Remove-Item Env:\EnableWindowsTargeting -ErrorAction SilentlyContinue } else { $env:EnableWindowsTargeting = $prevEwt }
    return [pscustomobject]@{ Entries = $found; Problems = $problems }
}

# ---------- 检测：npm ----------
function Parse-NpmOutdatedJson([string]$rel, [string]$raw) {
    $entries = @(); $problems = @()
    $s = $raw.IndexOf('{'); $e = $raw.LastIndexOf('}')
    if ($s -lt 0 -or $e -le $s) {
        # 无更新时 npm 输出 {}；连 {} 都没有 = 源不可达或 npm 出错，外观与「无更新」相同
        $problems += "$rel npm outdated 未返回 JSON（注册表不可达或 npm 出错，与「无更新」外观相同）"
        return [pscustomobject]@{ Entries = $entries; Problems = $problems }
    }
    $doc = $null
    try { $doc = ($raw.Substring($s, $e - $s + 1) | ConvertFrom-Json) } catch { $problems += "$rel npm JSON 解析失败：$($_.Exception.Message)"; return [pscustomobject]@{ Entries = $entries; Problems = $problems } }
    foreach ($prop in $doc.PSObject.Properties) {
        $cur = $prop.Value.current; if (-not $cur) { $cur = $prop.Value.wanted }
        $latest = $prop.Value.latest
        if (-not $latest -or -not $cur) { continue }
        if ((Compare-SemVer $cur $latest) -ge 0) { continue }
        $entries += [pscustomobject]@{
            Ecosystem = 'npm'; Id = $prop.Name; Current = $cur; Latest = $latest
            Class = (Get-UpdateClass $cur $latest); Owner = "$NpmDir/package.json"
            File = $null
            NotesUrl = "https://www.npmjs.com/package/$($prop.Name)/v/$latest"
        }
    }
    return [pscustomobject]@{ Entries = $entries; Problems = $problems }
}

function Get-NpmOutdated([string]$root) {
    $found = @(); $notes = @()
    $dir = Join-Path $root $NpmDir
    if (-not (Test-Path (Join-Path $dir 'package.json'))) { $notes += "$NpmDir/package.json 不存在，跳过 npm 检测"; return [pscustomobject]@{ Entries = $found; Notes = $notes } }
    if (-not (Get-Command npm -ErrorAction SilentlyContinue)) { $notes += '节点未装 npm，跳过 npm 检测（非致命）'; return [pscustomobject]@{ Entries = $found; Notes = $notes } }
    $raw = ''
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        Push-Location $dir
        # npm outdated 发现更新时退出码为 1，不能把退出码当失败判据
        $raw = (& npm outdated --json 2>$null | Out-String)
    } catch {
        $notes += "$NpmDir npm outdated 失败：$($_.Exception.Message)"
    } finally { Pop-Location; $ErrorActionPreference = $prev }
    $r = Parse-NpmOutdatedJson "$NpmDir" $raw
    foreach ($en in @($r.Entries)) { $en.File = (Join-Path $dir 'package.json'); $found += $en }
    # npm 侧一律非致命：节点可以没有 npm，且 npm 侧的新补面不影响既有覆盖
    $notes += @($r.Problems)
    return [pscustomobject]@{ Entries = $found; Notes = $notes }
}

# ---------- 改写：NuGet（只动匹配到的 PackageReference 元素，不整文件重写） ----------
function Set-NugetVersionInFile([string]$path, [string]$id, [string]$version) {
    $text = Read-Text $path
    $withBom = Test-HasBom $path
    $pat = '(?s)<PackageReference\b[^>]*Include="' + [regex]::Escape($id) + '"[^>]*?/?>'
    $rx = New-Object System.Text.RegularExpressions.Regex($pat)
    $hits = $rx.Matches($text)
    if ($hits.Count -eq 0) { return $false }
    $changed = $false
    $new = $text
    # 倒序替换：从后往前，前面匹配的下标才不被改动打偏（用 MatchEvaluator 委托会踩 PS 作用域
    # 的坑：委托里写 $script:changed，函数里的 $changed 仍是 $false —— 实测就是这么静默失败的）
    for ($i = $hits.Count - 1; $i -ge 0; $i--) {
        $m = $hits[$i]
        $tag = $m.Value
        $vm = [System.Text.RegularExpressions.Regex]::Match($tag, 'Version\s*=\s*"([^"]*)"')
        if (-not $vm.Success) { continue }
        if ($vm.Groups[1].Value -eq $version) { continue }
        $newTag = $tag.Remove($vm.Index, $vm.Length).Insert($vm.Index, 'Version="' + $version + '"')
        $new = $new.Remove($m.Index, $m.Length).Insert($m.Index, $newTag)
        $changed = $true
    }
    if (-not $changed) { return $false }
    Write-Text $path $new $withBom
    return $true
}

# ---------- 报告 ----------
function New-UpgradeTable($entries) {
    $lines = @()
    $lines += '| 包 | 当前 → 目标 | 类别 | 归属 | 变更记录 |'
    $lines += '|---|---|---|---|---|'
    foreach ($e in $entries) {
        $tag = $e.Class
        if (Test-BreakingCandidate $e) { $tag = '**' + $tag + '（破坏性候选）**' }
        $lines += ('| `{0}` | {1} → **{2}** | {3} | `{4}` | [说明]({5}) |' -f $e.Id, $e.Current, $e.Latest, $tag, $e.Owner, $e.NotesUrl)
    }
    return ($lines -join "`n")
}

function Get-AiSummary($entries) {
    $key = $env:DEP_AI_API_KEY
    if ([string]::IsNullOrWhiteSpace($key)) {
        return [pscustomobject]@{ Text = $null; Note = '未配置 `DEP_AI_API_KEY`，本次未生成变更说明（下表仅列出机械事实：版本变化与变更记录链接）' }
    }
    $list = @()
    foreach ($e in $entries) {
        $list += ('- [{0}] {1}：{2} → {3}（{4}，破坏性候选：{5}）{6}' -f $e.Ecosystem, $e.Id, $e.Current, $e.Latest, $e.Class, (Test-BreakingCandidate $e), $e.NotesUrl)
    }
    $sys = '你是依赖升级评审助手。只依据给定的包名与版本号作答，不得编造你没有依据的变更内容；'
    $sys += '无法确认的包必须写「未确认（需人工查变更记录）」，不要猜。输出中文 Markdown，不要开场白与结束语。'
    $usr = "下列依赖将从当前版本升级到目标版本。请逐包给出：`n"
    $usr += "1. 该版本区间的主要变更（1-2 句，没有把握就写「未确认」）；`n"
    $usr += "2. 是否有破坏性变更 / 迁移要求（有则写清改什么；没有依据就写「未确认」）；`n"
    $usr += "3. 对本项目（WPF + .NET 10 + WebView2 + SQLite，前端为 TS 边车）可能的影响。`n`n"
    $usr += "最后给一段不超过 5 行的「建议升级顺序」，破坏性候选排最后。`n`n升级清单：`n" + ($list -join "`n")
    $payload = @{
        model = $AiModel
        temperature = 0.2
        max_tokens = 2000
        messages = @(
            @{ role = 'system'; content = $sys },
            @{ role = 'user'; content = $usr }
        )
    }
    try {
        $json = $payload | ConvertTo-Json -Depth 6
        # 5.1 的 Invoke-RestMethod 会按默认编码发 body，中文与 emoji 会烂在路上 —— 显式给 UTF-8 字节
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($json)
        $resp = Invoke-WebRequest -Uri ($AiBaseUrl.TrimEnd('/') + '/chat/completions') -Method Post `
            -Headers @{ Authorization = "Bearer $key" } -ContentType 'application/json; charset=utf-8' `
            -Body $bytes -UseBasicParsing -TimeoutSec 180
        $text = [System.Text.Encoding]::UTF8.GetString($resp.RawContentStream.ToArray())
        $obj = $text | ConvertFrom-Json
        $content = $obj.choices[0].message.content
        if ([string]::IsNullOrWhiteSpace($content)) { return [pscustomobject]@{ Text = $null; Note = '模型返回空内容，已降级为机械事实' } }
        return [pscustomobject]@{ Text = $content; Note = ('由 `{0}`（{1}）生成，**需人工复核**——AI 摘要只作线索，不作判据' -f $AiModel, $AiBaseUrl) }
    } catch {
        return [pscustomobject]@{ Text = $null; Note = '模型调用失败（' + $_.Exception.Message + '），已降级为机械事实' }
    }
}

# =============================================================================
# 阳性对照：版本解析/比较/分类/改写/渲染 —— 都是「写坏看不出来」的一类
# （比较写成字符串比较，表现恰好是「今天没有要升的包」）
# =============================================================================
if ($SelfTest) {
    Write-Host '=== 阳性对照（每条判据各必须被证伪，合法样例必须无误报）==='
    $failed = 0
    function Assert-True { param($name, $cond)
        if ($cond) { Write-Host ("  [ok]   " + $name) } else { Write-Host ("  [FAIL] " + $name) -ForegroundColor Red; $script:failed++ }
    }
    function Assert-Eq { param($name, $want, $got)
        if ($want -eq $got) { Write-Host ("  [ok]   " + $name) } else { Write-Host ("  [FAIL] $name（期望 $want，实得 $got）") -ForegroundColor Red; $script:failed++ }
    }

    Write-Host '-- 版本解析 --'
    Assert-Eq '三段版本' 10 ((Get-SemVerParts '10.0.12').Major)
    Assert-Eq '四段版本（ChromeProtocol 形态）' '1367902' ((Get-SemVerParts '2.1.1.1367902').Extra)
    Assert-Eq '预发布标识' 'alpha' ((Get-SemVerParts '0.1.0-alpha').Prerelease)
    Assert-True '非数字段判为不可比' ($null -eq (Get-SemVerParts 'abc'))

    Write-Host '-- 版本比较（数字比较，非字符串） --'
    Assert-True '1.2.3 < 1.2.4' ((Compare-SemVer '1.2.3' '1.2.4') -lt 0)
    Assert-True '1.9.0 < 1.10.0（字符串比较会判反）' ((Compare-SemVer '1.9.0' '1.10.0') -lt 0)
    Assert-True '1.0.0-alpha < 1.0.0' ((Compare-SemVer '1.0.0-alpha' '1.0.0') -lt 0)
    Assert-True '13.0.4 < 13.0.4 为相等' ((Compare-SemVer '13.0.4' '13.0.4') -eq 0)
    Assert-True '2.1.1.1367902 < 2.1.1.1367903（第四段参与比较）' ((Compare-SemVer '2.1.1.1367902' '2.1.1.1367903') -lt 0)

    Write-Host '-- 类别判定 --'
    Assert-Eq 'major' 'major' (Get-UpdateClass '4.14.0' '5.0.0')
    Assert-Eq 'minor' 'minor' (Get-UpdateClass '4.14.0' '4.15.0')
    Assert-Eq 'patch' 'patch' (Get-UpdateClass '1.6.0' '1.6.1')

    Write-Host '-- 破坏性候选 --'
    Assert-True '大版本即候选' (Test-BreakingCandidate ([pscustomobject]@{ Class = 'major'; Current = '1.0.0'; Latest = '2.0.0' }))
    Assert-True '0.x 次版本也算候选' (Test-BreakingCandidate ([pscustomobject]@{ Class = 'minor'; Current = '0.9.0'; Latest = '0.10.0' }))
    Assert-True '1.x 次版本不算候选' (-not (Test-BreakingCandidate ([pscustomobject]@{ Class = 'minor'; Current = '1.2.0'; Latest = '1.3.0' })))

    Write-Host '-- dotnet 输出解析（还原失败也是合法 JSON 且退出码 0） --'
    $restoreFail = '{ "version": 1, "problems": [ { "text": "还原失败。运行 dotnet restore 以了解有关问题的更多详细信息。", "level": "error" } ] }'
    $r = Parse-NugetOutdatedJson 'src/SideDesk/SideDesk.csproj' $restoreFail
    Assert-True '还原失败必须报为问题（不能读成「无更新」）' (@($r.Problems).Count -ge 1)
    Assert-Eq '还原失败时不得产出条目' 0 (@($r.Entries).Count)
    $okJson = '{"version":1,"projects":[{"path":"p.csproj","frameworks":[{"framework":"net10.0","topLevelPackages":[{"id":"Markdig","requestedVersion":"1.4.0","resolvedVersion":"1.4.0","latestVersion":"1.5.0"},{"id":"Velopack","requestedVersion":"1.2.0","resolvedVersion":"1.2.0","latestVersion":"1.2.0"}]}]}]}'
    $r2 = Parse-NugetOutdatedJson 'p.csproj' $okJson
    Assert-Eq '正常输出取到 1 条' 1 (@($r2.Entries).Count)
    Assert-True '版本相同的不入清单' (-not (@($r2.Entries) | Where-Object { $_.Id -eq 'Velopack' }))
    Assert-Eq '类别判定为 minor' 'minor' (@($r2.Entries)[0].Class)
    Assert-True '无 JSON 时报问题' (@((Parse-NugetOutdatedJson 'p.csproj' 'Determining projects to restore...').Problems).Count -ge 1)

    Write-Host '-- npm 输出解析 --'
    $npmJson = '{"typescript":{"current":"7.0.1","wanted":"7.0.2","latest":"7.1.0"}}'
    $r3 = Parse-NpmOutdatedJson 'gateway' $npmJson
    Assert-Eq 'npm 取到 1 条' 1 (@($r3.Entries).Count)
    Assert-Eq 'npm 目标版本取 latest 而非 wanted' '7.1.0' (@($r3.Entries)[0].Latest)
    $r4 = Parse-NpmOutdatedJson 'gateway' '{}'
    Assert-Eq '无更新（{}）不报问题' 0 (@($r4.Problems).Count)
    $r5 = Parse-NpmOutdatedJson 'gateway' ''
    Assert-True '空输出（源不可达）必须报问题' (@($r5.Problems).Count -ge 1)

    Write-Host '-- csproj 改写（只动命中的元素） --'
    $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("dep-upgrade-selftest-" + [Guid]::NewGuid().ToString('N') + '.csproj')
    $fixture = @"
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="Markdig" Version="1.4.0" />
    <PackageReference Include="Markdig.Extensions" Version="9.9.9" />
  </ItemGroup>
</Project>
"@
    Write-Text $tmp $fixture $true
    $ok = Set-NugetVersionInFile $tmp 'Markdig' '1.5.0'
    $after = Read-Text $tmp
    Assert-True '命中并改写' $ok
    Assert-True '版本已替换' ($after -match 'Include="Markdig" Version="1\.5\.0"')
    Assert-True '前缀相同的另一个包未被误改' ($after -match 'Include="Markdig\.Extensions" Version="9\.9\.9"')
    Assert-True 'BOM 保持' (Test-HasBom $tmp)
    Remove-Item $tmp -Force

    Write-Host '-- 正文渲染 --'
    $fixtureEntries = @(
        [pscustomobject]@{ Ecosystem = 'nuget'; Id = 'Velopack'; Current = '1.2.0'; Latest = '2.0.0'; Class = 'major'; Owner = 'src/SideDesk/SideDesk.csproj'; NotesUrl = 'https://example.invalid/velopack' },
        [pscustomobject]@{ Ecosystem = 'npm'; Id = 'typescript'; Current = '7.0.1'; Latest = '7.0.2'; Class = 'patch'; Owner = 'gateway/package.json'; NotesUrl = 'https://example.invalid/typescript' }
    )
    $table = New-UpgradeTable $fixtureEntries
    Assert-True '表含版本变化' ($table -match '1\.2\.0 → \*\*2\.0\.0\*\*')
    Assert-True '大版本被标为破坏性候选' ($table -match '\*\*major（破坏性候选）\*\*')

    <#
      模型降级也要自检：把「没生成摘要」与「没有破坏性变更」两种外观区分开，
      正是本脚本存在的理由（否则又一次「失败与无事发生无法区分」）。
    #>
    $savedKey = $env:DEP_AI_API_KEY
    $env:DEP_AI_API_KEY = ''
    $ai = Get-AiSummary $fixtureEntries
    Assert-True '缺凭据时降级为机械事实' ($null -eq $ai.Text)
    Assert-True '降级原因被写明（不是静默省略）' ($ai.Note -match 'DEP_AI_API_KEY')
    if ($savedKey) { $env:DEP_AI_API_KEY = $savedKey }

    Write-Host ''
    if ($script:failed -gt 0) { Write-Host ("阳性对照失败 {0} 条" -f $script:failed) -ForegroundColor Red; exit 1 }
    Write-Host '阳性对照全部通过'
    exit 0
}

# =============================================================================
# 主流程
# =============================================================================
Write-Host '=== 依赖升级检测（#426）==='
Write-Host ("仓库根：{0}" -f $RepoRoot)

$allEntries = @(); $fatal = @(); $notes = @()
$nu = Get-NugetOutdated $RepoRoot
$allEntries += @($nu.Entries); $fatal += @($nu.Problems)
$np = Get-NpmOutdated $RepoRoot
$allEntries += @($np.Entries); $notes += @($np.Notes)

foreach ($p in $notes) { Write-Host ("::warning::" + $p) }
foreach ($p in $fatal) { Write-Host ("::error::" + $p) }

# 排序：破坏性候选排最后（正文里「按风险递增」读），同类按名字
$allEntries = @($allEntries | Sort-Object @{ Expression = { if (Test-BreakingCandidate $_) { 1 } else { 0 } } }, @{ Expression = { $_.Id } })

if ($fatal.Count -eq 0 -and $allEntries.Count -eq 0) {
    Write-Host '未发现可升级的直接依赖。'
} elseif ($allEntries.Count -gt 0) {
    Write-Host ("发现 {0} 个可升级的直接依赖：" -f $allEntries.Count)
    Write-Host (New-UpgradeTable $allEntries)
}

$summary = @()
$summary += '### 依赖升级检测（#426）'
$summary += ''
if ($fatal.Count -gt 0) {
    $summary += '**检测不完整，本次不产出升级 PR**（不完整的清单比没有清单更危险：它会让人以为「就这些」）。'
    $summary += ''
    $summary += '#### 检测失败'
    foreach ($p in $fatal) { $summary += ('- ' + $p) }
} elseif ($allEntries.Count -eq 0) {
    $summary += '未发现可升级的直接依赖。'
} else {
    $summary += (New-UpgradeTable $allEntries)
}
if ($notes.Count -gt 0) {
    $summary += ''
    $summary += '#### 检测告警（非致命）'
    foreach ($p in $notes) { $summary += ('- ' + $p) }
}
if ($env:GITHUB_STEP_SUMMARY) { Add-Content -Path $env:GITHUB_STEP_SUMMARY -Value ($summary -join "`n") -Encoding UTF8 }

if ($fatal.Count -gt 0) {
    Write-Host ''
    Write-Host '检测不完整，已中止（未改写文件、未建分支、未开 PR）。修好节点上的还原/网络后重跑。'
    exit 1
}

if (-not $Apply) {
    Write-Host ''
    Write-Host '（只检测模式：未改写文件、未建分支、未开 PR。要执行升级请加 -Apply）'
    exit 0
}

if ($allEntries.Count -eq 0) {
    Write-Host '无可升级项，跳过 -Apply 的落盘与开 PR。'
    exit 0
}

# ---------- -Apply：改写 → 提交 → 推送 → 开/更新 PR ----------
$RepoDir = Join-Path $RepoRoot '.git'
if (-not (Test-Path $RepoDir)) { Write-Host '::error::-Apply 需要 git 仓库（.git 不存在）'; exit 1 }
$dirty = (& git -C $RepoRoot status --porcelain | Out-String).Trim()
if ($dirty -ne '') {
    # 直接 checkout -B 会把别人未提交的工作踩掉 —— 宁可不开 PR
    Write-Host '::error::-Apply 前工作区必须干净（避免覆盖未提交内容）'
    Write-Host $dirty
    exit 1
}

$token = $env:DEP_PR_TOKEN
$usingDedicatedToken = $true
if ([string]::IsNullOrWhiteSpace($token)) { $token = $env:GH_TOKEN; $usingDedicatedToken = $false }
if ([string]::IsNullOrWhiteSpace($token)) { $token = $env:GITHUB_TOKEN; $usingDedicatedToken = $false }
if ([string]::IsNullOrWhiteSpace($token)) { Write-Host '::error::缺少 token（DEP_PR_TOKEN / GH_TOKEN / GITHUB_TOKEN 都为空）'; exit 1 }
$repo = $env:GITHUB_REPOSITORY

# 每次都从最新 dev 重新检测并重放，滚动 PR 自愈（不会把上一周的陈旧升级叠上来）
& git -C $RepoRoot fetch --quiet origin dev
if ($LASTEXITCODE -ne 0) { Write-Host '::error::fetch origin dev 失败'; exit 1 }
& git -C $RepoRoot checkout --quiet -B $Branch origin/dev
if ($LASTEXITCODE -ne 0) { Write-Host ("::error::checkout -B {0} 失败" -f $Branch); exit 1 }

$applied = @(); $missed = @()
foreach ($e in $allEntries) {
    if ($e.Ecosystem -eq 'nuget') {
        if (Set-NugetVersionInFile $e.File $e.Id $e.Latest) { $applied += $e } else { $missed += $e }
    }
}
$npmEntries = @($allEntries | Where-Object { $_.Ecosystem -eq 'npm' })
if ($npmEntries.Count -gt 0) {
    $npmDir = Join-Path $RepoRoot $NpmDir
    $args = @('install', '--save-dev')
    foreach ($e in $npmEntries) { $args += ($e.Id + '@' + $e.Latest) }
    Push-Location $npmDir
    try {
        & npm @args 2>&1 | Out-String | Write-Host
        if ($LASTEXITCODE -eq 0) { $applied += $npmEntries } else { $missed += $npmEntries }
    } finally { Pop-Location }
}

foreach ($e in $missed) { Write-Host ("::warning::未能落盘（文件里找不到该包或 npm 失败）：{0}" -f $e.Id) }

# 显式暂存（不能指望 git commit 自己发现改动：不 stage 就 commit，git 会以
# 「修改尚未加入提交」失败——本地实测踩到过）。只暂存本脚本会改的那几个文件，
# 不用 `git add -A`：避免把工作区里别的东西一并裹进来。
$paths = @()
foreach ($e in $allEntries) { $paths += $e.File.Substring($RepoRoot.Length + 1).Replace('\', '/') }
if ($npmEntries.Count -gt 0) { $paths += ($NpmDir + '/package-lock.json') }
$paths = @($paths | Sort-Object -Unique)
& git -C $RepoRoot add -- $paths
if ($LASTEXITCODE -ne 0) { Write-Host '::error::git add 失败'; exit 1 }

$staged = (& git -C $RepoRoot diff --cached --name-only | Out-String).Trim()
if ([string]::IsNullOrWhiteSpace($staged)) {
    Write-Host '检测到更新但落盘后无差异（版本已相同，或文件里找不到该包），跳过提交与开 PR。'
    exit 0
}
Write-Host '将要提交的改动：'
Write-Host $staged
$untracked = (& git -C $RepoRoot status --porcelain | Where-Object { $_ -notmatch '^[MARD]' } | Out-String).Trim()
if ($untracked -ne '') { Write-Host ("::warning::工作区还有未纳入本次提交的改动：`n" + $untracked) }

$date = (Get-Date).ToString('yyyy-MM-dd')
$title = ('chore: 依赖升级（{0}）' -f $date)
& git -C $RepoRoot -c user.name='github-actions[bot]' -c user.email='41898282+github-actions[bot]@users.noreply.github.com' `
    commit --quiet -m ('chore: 依赖升级（{0}）' -f $date) `
    -m ('关联 #{0}（依赖升级滚动 PR：由 tools/dep-upgrade.ps1 生成，待人工确认破坏性变更）' -f $TrackingIssue)
if ($LASTEXITCODE -ne 0) { Write-Host '::error::git commit 失败'; exit 1 }

& git -C $RepoRoot fetch --quiet origin $Branch 2>$null
$remoteBranchExists = ($LASTEXITCODE -eq 0)
$pushUrl = ('https://x-access-token:{0}@github.com/{1}.git' -f $token, $repo)
if ($remoteBranchExists) {
    # 租约必须写成显式的 `--force-with-lease=<ref>:<sha>`：直推 URL（没有 remote 名）时
    # 裸的 --force-with-lease 解析不到 remote-tracking ref，git 直接以 "stale info" 拒绝
    # —— 也就是说从第二周起每次都推不上去（本地裸仓实测）。
    $leaseRef = 'refs/heads/' + $Branch
    $expected = ((& git -C $RepoRoot rev-parse --verify --quiet ('refs/remotes/origin/' + $Branch)) | Out-String).Trim()
    if ([string]::IsNullOrWhiteSpace($expected)) {
        Write-Host '::warning::取不到远端滚动分支的 SHA，退化为普通推送'
        & git -C $RepoRoot push --quiet $pushUrl ('HEAD:refs/heads/' + $Branch)
    } else {
        & git -C $RepoRoot push --quiet ('--force-with-lease={0}:{1}' -f $leaseRef, $expected) $pushUrl ('HEAD:refs/heads/' + $Branch)
    }
} else {
    & git -C $RepoRoot push --quiet $pushUrl ('HEAD:refs/heads/' + $Branch)
}
if ($LASTEXITCODE -ne 0) { Write-Host '::error::git push 失败'; exit 1 }

# ---------- PR ----------
$apiBase = ('https://api.github.com/repos/{0}' -f $repo)
$headers = @{ Authorization = "Bearer $token"; Accept = 'application/vnd.github+json'; 'User-Agent' = 'sidedesk-dep-upgrade' }

$ai = Get-AiSummary $applied
$body = @()
$body += ('关联 #{0}' -f $TrackingIssue)
$body += ''
$body += ('本 PR 由 `tools/dep-upgrade.ps1`（`dep-upgrade.yml` 的 deps 作业）自动生成：每周检测 nuget/npm 直接依赖更新，' +
           '把「当前 → 目标 + 逐包变更说明」放在一起供人工确认。**机器只提议，合并前请人工判断破坏性变更。**')
$body += ''
$body += ('- 检测时间：{0}' -f (Get-Date).ToString('yyyy-MM-dd HH:mm'))
$body += ('- 分支：`{0}`（滚动分支，下周覆盖而非另开分支）' -f $Branch)
$body += ''
$body += '## 升级清单'
$body += ''
# 只列**实际落盘**的条目：正文说升了而 diff 里没有，是最容易骗过 review 的一种失真
$body += (New-UpgradeTable $applied)
if ($missed.Count -gt 0) {
    $body += ''
    $body += '### 未能落盘（不在本 PR 的 diff 里，需人工处理）'
    $body += ''
    foreach ($e in $missed) { $body += ('- `{0}` {1} → {2}（{3}）：文件里没找到该引用，或改写的命令失败' -f $e.Id, $e.Current, $e.Latest, $e.Owner) }
}
$body += ''
$body += '## 变更说明'
$body += ''
if ($ai.Text) { $body += $ai.Text } else { $body += '_本次未生成。_' }
$body += ''
$body += ('> {0}' -f $ai.Note)
$body += ''
$body += '## 复核要点'
$body += ''
$body += '- 标「破坏性候选」的包（大版本，以及 0.x 期的次版本）必须逐项确认迁移要求后再合；不确认就关掉本 PR，升级留给人工。'
$body += '- 本仓库依赖版本是**刻意 pin 死**的（#98：通配符会让 restore 漂移、构建不可复现），本 PR 改的是 pin 的具体值，不是引入通配符。'
$body += '- Dependabot 的 version updates 已停（nuget 段 `open-pull-requests-limit: 0`），安全告警（Dependabot alerts）照旧。'
$body += ''
if (-not $usingDedicatedToken) {
    # 这一节必须显式写：GITHUB_TOKEN 建的 PR 不会触发 pull_request 工作流，PR 上会一条 check 都没有
    $body += '## ⚠️ CI 触发说明'
    $body += ''
    $body += ('本 PR 用 `GITHUB_TOKEN` 创建。GitHub 的限制是：**用 `GITHUB_TOKEN` 触发的事件不会新建工作流 run**，' +
              '所以 `pull_request` 上的 CI 不会自动跑，PR 上没有 check —— 按 `docs/workflow.md` 的合并前置条件，此时不能合并。')
    $body += ''
    $body += '兜底：本脚本已接着用 `workflow_dispatch` 在同一个 commit 上补跑验证链（`verify.yml` + `package.yml`），check 会挂到这个 commit 上。'
    $body += '要彻底解决（让下次自动触发），请配置仓库 secret `DEP_PR_TOKEN`（细粒度 PAT：contents + pull-requests 写权限）。'
}
$bodyText = ($body -join "`n")

$existing = $null
$owner = $repo.Substring(0, $repo.IndexOf('/'))
try {
    # head 的参数格式是 owner:branch —— 用仓库名当 owner 会永远查不到（静默建重复 PR）
    $found = Invoke-RestMethod -Uri ($apiBase + '/pulls?state=open&head=' + $owner + ':' + $Branch) -Headers $headers -Method Get
    if (@($found).Count -gt 0) { $existing = @($found)[0] }
} catch { Write-Host ('::warning::查询已有 PR 失败：' + $_.Exception.Message) }

try {
    if ($existing) {
        Invoke-RestMethod -Uri ($apiBase + '/pulls/' + $existing.number) -Headers $headers -Method Patch `
            -ContentType 'application/json; charset=utf-8' `
            -Body ([System.Text.Encoding]::UTF8.GetBytes((@{ title = $title; body = $bodyText } | ConvertTo-Json -Depth 4))) | Out-Null
        Write-Host ('已更新 PR #' + $existing.number)
    } else {
        $created = Invoke-RestMethod -Uri ($apiBase + '/pulls') -Headers $headers -Method Post `
            -ContentType 'application/json; charset=utf-8' `
            -Body ([System.Text.Encoding]::UTF8.GetBytes((@{ title = $title; head = $Branch; base = 'dev'; body = $bodyText } | ConvertTo-Json -Depth 4)))
        Write-Host ('已创建 PR #' + $created.number + '：' + $created.html_url)
    }
} catch {
    Write-Host ('::error::开/更新 PR 失败：' + $_.Exception.Message)
    exit 1
}

if (-not $usingDedicatedToken) {
    # #426/#611：用 GITHUB_TOKEN 建的 PR **不会触发 pull_request 工作流**，故建完 PR 主动补跑验证链，
    # 让 check 落在同一个 commit 上。**两个工作流都要补**——拆文件后验证（build-test / gates）在
    # verify.yml、出包在 package.yml；只补一个会让该 PR 缺一半 check（按「合并前置条件」不可合并）。
    foreach ($wf in 'verify.yml', 'package.yml') {
        try {
            Invoke-RestMethod -Uri ($apiBase + "/actions/workflows/$wf/dispatches") -Headers $headers -Method Post `
                -ContentType 'application/json; charset=utf-8' `
                -Body ([System.Text.Encoding]::UTF8.GetBytes((@{ ref = $Branch } | ConvertTo-Json))) | Out-Null
            Write-Host "已补触发 $wf（workflow_dispatch，check 落在同一 commit）"
        } catch {
            Write-Host ('::warning::补触发 ' + $wf + ' 失败（请人工 gh workflow run ' + $wf + ' --ref ' + $Branch + '）：' + $_.Exception.Message)
        }
    }
}

Write-Host '完成。'
exit 0
