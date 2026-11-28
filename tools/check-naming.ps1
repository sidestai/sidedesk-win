# =============================================================================
# check-naming.ps1 — 命名 ↔ 目录一致性门禁（#567）
#
# 判据来源：docs/ui-componentization.md「UI 目录职责边界」+ 现有代码的既成语义。
# 这些规则在全库扫描里 100% 成立（零处存量违规），所以本门禁**不带基线**——
# 它保护的是「已经整洁的现状不被破坏」，不需要棘轮。
#
# 为什么值得做成门禁：命名与落点漂移是**沉默的**——FooService 放进 Views/
# 编译照过、评审容易漏，等发现时已经有三四个同类散在各处，再收拢就要改引用。
# 纯路径判定、零语义判断，误报代价为零。
#
# 类名口径与 check-ui-decoupling 一致：取文件名首个 . 之前的部分
# （Foo.Bar.cs → Foo，partial 分片归并）。
#
# 用法：powershell -ExecutionPolicy Bypass -File tools/check-naming.ps1
#       -SelfTest：只跑判据自身的证伪用例（纯函数、不扫仓库、不联网）
# =============================================================================
param([switch]$SelfTest)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$SrcDir = Join-Path $Root 'src/SideDesk'
$Prefix = 'src/SideDesk/'

# 后缀 → 允许落点的目录（相对 src/SideDesk，不含前缀斜杠）
$rules = @(
    @{ Suffix = 'Service'; Dirs = @('Services'); Note = '服务类归属 Services/（含子目录）' }
    @{ Suffix = 'ViewModel'; Dirs = @('ViewModels'); Note = 'ViewModel 归属 ViewModels/' }
    @{ Suffix = 'Page'; Dirs = @('Views'); Note = '设置页等流程界面归属 Views/' }
    @{ Suffix = 'Panel'; Dirs = @('Controls'); Note = '侧栏可复用面板控件归属 Controls/' }
    @{ Suffix = 'Dialog'; Dirs = @('Views', 'Windows'); Note = '对话框归属 Views/（流程内）或 Windows/（宿主级）' }
)

# 判据（纯函数，-SelfTest 直接驱动）：给定「类名 + 相对 src/SideDesk 的目录」，返回违规文案或 null。
# 抽成函数是为了让对照能构造输入——扫描循环本身不可测（它只读真实仓库）。
function Get-NamingViolation {
    param([string]$Class, [string]$Dir)
    if (-not $Class) { return $null }
    if (-not $Dir) { $Dir = '.' }
    foreach ($r in $rules) {
        $suffix = $r.Suffix
        if ($Class -eq $suffix) { continue }        # 类名恰为后缀本身，不算
        if (-not $Class.EndsWith($suffix)) { continue }
        $ok = $false
        foreach ($d in $r.Dirs) {
            if ($Dir -eq $d -or $Dir.StartsWith($d + '/')) { $ok = $true; break }
        }
        if ($ok) { return $null }
        $allow = ($r.Dirs | ForEach-Object { 'src/SideDesk/' + $_ }) -join ' 或 '
        return ('[命名] {0} 的类 {1} 以 {2} 结尾，却不在 {3} ——{4}（判据见 docs/ui-componentization.md）' -f $Dir, $Class, $suffix, $allow, $r.Note)
    }
    return $null
}

if ($SelfTest) {
    Write-Host '=== check-naming -SelfTest（阳性对照 + 阴性对照）==='
    $fail = 0
    function Assert-Case([string]$Name, [bool]$Ok, [string]$Detail) {
        if ($Ok) { Write-Host ('  ok   ' + $Name) }
        else { Write-Host ('  FAIL ' + $Name + '：' + $Detail); $script:fail++ }
    }

    # ---- 阳性对照：合法落点必须零违规 ----
    Assert-Case 'Service 在 Services/（阳性）' ($null -eq (Get-NamingViolation 'CloudDriveService' 'Services')) '期望无违规'
    Assert-Case 'Service 在 Services/ 子目录（阳性）' ($null -eq (Get-NamingViolation 'FooService' 'Services/Modules')) '期望无违规'
    Assert-Case 'ViewModel 在 ViewModels/（阳性）' ($null -eq (Get-NamingViolation 'SettingsViewModel' 'ViewModels')) '期望无违规'
    Assert-Case 'Dialog 在 Windows/（阳性）' ($null -eq (Get-NamingViolation 'PickWindowDialog' 'Windows')) '期望无违规'
    Assert-Case '非规则后缀不受约束（阳性）' ($null -eq (Get-NamingViolation 'Helper' 'Views')) '期望无违规'
    Assert-Case '类名恰为后缀本身不算（阳性）' ($null -eq (Get-NamingViolation 'Service' 'Views')) '期望无违规'

    # ---- 阴性对照：错落点必须被检出 ----
    Assert-Case 'Service 放进 Views/ 被检出（阴性）' ($null -ne (Get-NamingViolation 'FooService' 'Views')) '期望违规'
    Assert-Case 'ViewModel 放进 Services/ 被检出（阴性）' ($null -ne (Get-NamingViolation 'FooViewModel' 'Services')) '期望违规'
    Assert-Case 'Panel 放进 Views/ 被检出（阴性）' ($null -ne (Get-NamingViolation 'FooPanel' 'Views')) '期望违规'

    # ---- 边界：前缀相同的目录名不得误判（Services2/ 不等于 Services/）----
    Assert-Case 'Services2 不算 Services（边界）' ($null -ne (Get-NamingViolation 'FooService' 'Services2')) '期望违规（前缀相同不等于同一目录）'

    if ($fail -gt 0) { Write-Host ('::error::SelfTest 失败 {0} 例' -f $fail); exit 1 }
    Write-Host '    SelfTest 全绿（6 阳性 + 3 阴性 + 1 边界）'
    exit 0
}

$errors = New-Object System.Collections.Generic.List[string]

Write-Host '=== check-naming ==='

$files = @(Get-ChildItem -Path $SrcDir -Recurse -Include '*.cs' |
    Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' })

$checked = 0
foreach ($f in $files) {
    $rel = $f.FullName.Substring($Root.Length + 1).Replace('\', '/')
    if (-not $rel.StartsWith($Prefix)) { continue }
    $inner = $rel.Substring($Prefix.Length)
    $dir = Split-Path $inner -Parent
    if (-not $dir) { $dir = '.' }
    $cls = [System.IO.Path]::GetFileName($f.FullName).Split('.')[0]

    foreach ($r in $rules) {
        if ($cls -eq $r.Suffix) { continue }
        if (-not $cls.EndsWith($r.Suffix)) { continue }
        $checked++
    }

    $v = Get-NamingViolation $cls $dir
    if ($v) { $errors.Add($v) }
}

Write-Host ('    按后缀判定 {0} 处（扫描 {1} 个 .cs）' -f $checked, $files.Count)

Write-Host ''
Write-Host '=== 问题摘要 ==='
Write-Host ('    ERROR: {0}' -f $errors.Count)
foreach ($e in $errors) { Write-Host ('    - ' + $e) }
if ($errors.Count -gt 0) { exit 1 }
Write-Host '    命名与落点一致'
