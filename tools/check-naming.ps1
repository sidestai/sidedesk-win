# =============================================================================
# check-naming.ps1 — 命名 ↔ 目录一致性门禁（#567）
#
# 判据来源：docs/ui-componentization.md「UI 目录职责边界」+ 现有代码的既成语义。
# 这些规则在全库扫描里 100% 成立（零处存量违规），所以本门禁**不带基线**——
# 它保护的是「已经整洁的现状不被破坏」，不需要棘轮。
#
# 为什么值得做成门禁：命名与落点漂移是**沉默的**——`FooService` 放进 Views/
# 编译照过、评审容易漏，等发现时已经有三四个同类散在各处，再收拢就要改引用。
# 纯路径判定、零语义判断，误报代价为零。
#
# 类名口径与 check-ui-decoupling 一致：取文件名首个 `.` 之前的部分
# （`Foo.Bar.cs` → `Foo`，partial 分片归并）。
#
# 用法：powershell -ExecutionPolicy Bypass -File tools/check-naming.ps1
# =============================================================================

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$SrcDir = Join-Path $Root 'src/SideDesk'
$Prefix = 'src/SideDesk/'

$errors = New-Object System.Collections.Generic.List[string]

# 后缀 → 允许落点的目录（相对 src/SideDesk，不含前缀斜杠）
$rules = @(
    @{ Suffix = 'Service'; Dirs = @('Services'); Note = '服务类归属 Services/（含子目录）' }
    @{ Suffix = 'ViewModel'; Dirs = @('ViewModels'); Note = 'ViewModel 归属 ViewModels/' }
    @{ Suffix = 'Page'; Dirs = @('Views'); Note = '设置页等流程界面归属 Views/' }
    @{ Suffix = 'Panel'; Dirs = @('Controls'); Note = '侧栏可复用面板控件归属 Controls/' }
    @{ Suffix = 'Dialog'; Dirs = @('Views', 'Windows'); Note = '对话框归属 Views/（流程内）或 Windows/（宿主级）' }
)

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
        $suffix = $r.Suffix
        if ($cls -eq $suffix) { continue }                      # 类名恰为后缀本身，不算
        if (-not $cls.EndsWith($suffix)) { continue }
        $checked++

        $ok = $false
        foreach ($d in $r.Dirs) {
            if ($dir -eq $d -or $dir.StartsWith("$d/")) { $ok = $true; break }
        }
        if (-not $ok) {
            $allow = ($r.Dirs | ForEach-Object { "src/SideDesk/$_" }) -join ' 或 '
            $errors.Add("[命名] $rel 的类 $cls 以 $suffix 结尾，却不在 $allow ——$($r.Note)（判据见 docs/ui-componentization.md）")
        }
    }
}

Write-Host ("    按后缀判定 {0} 处（扫描 {1} 个 .cs）" -f $checked, $files.Count)

Write-Host ''
Write-Host '=== 问题摘要 ==='
Write-Host ("    ERROR: {0}" -f $errors.Count)
foreach ($e in $errors) { Write-Host "    - $e" }
if ($errors.Count -gt 0) { exit 1 }
Write-Host '    命名与落点一致'
