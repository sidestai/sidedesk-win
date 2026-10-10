# =============================================================================
# pack-plugins.ps1 — 纯静态 HTML 插件的分发打包（issue #196）
#
# 解决的问题：无 csproj 的 HTML 插件既不在解决方案里、也不被任何构建脚本引用，
# 「功能写完了，装不上」。本脚本是那条缺失的路径：
#
#   读 plugins/market/manifest.json（声明发布什么、发到哪条通道）
#     → 校验每个插件目录的 plugin.json 与它引用的文件都真的在
#     → 产出 dist/plugins/<id>-<version>.zip（zip 内平铺，宿主 PluginMarketBridge
#        解包后能直接在根找到 plugin.json）
#     → 产出 dist/plugins/market-index.json（id/version/url/sha256/权限声明）
#     → 声明了 sample 通道的，额外拷一份到 _PACK/market-samples/（随安装包，离线可用）
#
# 单一真源：id / 版本 / 权限 / 入口文件全部从插件目录的 plugin.json 读取，
# 清单只声明「发不发、发到哪」——避免两处版本号漂移（ADR-0020 口径）。
#
# 退出码：ERROR>0 → 1（校验失败即不产出，避免把坏包发出去）
# 用法：
#   powershell -ExecutionPolicy Bypass -File tools/pack-plugins.ps1
#   powershell -ExecutionPolicy Bypass -File tools/pack-plugins.ps1 -Verify        # 只校验不产出
#   powershell -ExecutionPolicy Bypass -File tools/pack-plugins.ps1 -BaseUrl https://cdn.example.com/plugins
# =============================================================================
param(
    [string]$OutDir = '',
    [string]$SampleDir = '',
    [string]$BaseUrl = '',
    [switch]$Verify
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $OutDir) { $OutDir = Join-Path $Root 'dist\plugins' }
if (-not $SampleDir) { $SampleDir = Join-Path $Root '_PACK\market-samples' }
$ManifestPath = Join-Path $Root 'plugins\market\manifest.json'

function Read-Utf8([string]$path) { [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) }

$errors = New-Object System.Collections.Generic.List[string]
if (-not (Test-Path $ManifestPath)) {
    Write-Host "分发清单不存在：$ManifestPath（issue #196）" -ForegroundColor Red
    exit 1
}
$manifest = (Read-Utf8 $ManifestPath) | ConvertFrom-Json
Write-Host ("[1/3] 读清单：{0} 个待分发插件" -f @($manifest.staticPlugins).Count)

# ---------------------------------------------------------------------------
Write-Host '[2/3] 逐个校验插件目录（plugin.json 与它引用的文件）...'
$resolved = @()
foreach ($entry in $manifest.staticPlugins) {
    $dirName = $entry.directory
    $pluginDir = Join-Path $Root ("plugins\" + $dirName)
    if (-not (Test-Path $pluginDir)) { $errors.Add("清单登记了不存在的插件目录：$dirName"); continue }

    $cfgPath = Join-Path $pluginDir 'plugin.json'
    if (-not (Test-Path $cfgPath)) { $errors.Add("$dirName 缺 plugin.json"); continue }
    $cfg = (Read-Utf8 $cfgPath) | ConvertFrom-Json
    if ($cfg.mode -ne 'html') {
        $errors.Add("$dirName 不是 html 模式（mode=$($cfg.mode)）——带 csproj 的插件走各自构建，本脚本只管纯静态")
        continue
    }
    # plugin.json 引用的文件必须存在：宿主安装时也会校验 moduleHtml，这里提前红，别把坏包发出去
    # （icon 可能是 emoji 存量——红线 #10 允许存量但不新增，只有看起来像文件路径时才校验）
    $refs = @()
    if ($cfg.moduleHtml) { $refs += [string]$cfg.moduleHtml }
    if ($cfg.settingsHtml) { $refs += [string]$cfg.settingsHtml }
    if ($cfg.icon -and ([string]$cfg.icon) -match '\.\w{2,4}$') { $refs += [string]$cfg.icon }
    if (-not $cfg.moduleHtml) { $errors.Add("$dirName 是 html 模式但没有 moduleHtml——宿主装上也打不开") }
    foreach ($rel in $refs) {
        if (-not (Test-Path (Join-Path $pluginDir $rel))) {
            $errors.Add("$dirName 的 plugin.json 引用了不存在的文件：$rel")
        }
    }
    if ([string]::IsNullOrWhiteSpace($cfg.id)) { $errors.Add("$dirName 的 plugin.json 缺 id"); continue }

    $fileCount = @(Get-ChildItem -Path $pluginDir -Recurse -File | Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }).Count
    Write-Host ("    {0,-16} id={1,-20} v{2,-8} {3} 个文件" -f $dirName, $cfg.id, $cfg.version, $fileCount)
    $resolved += [pscustomobject]@{ Entry = $entry; Cfg = $cfg; Dir = $pluginDir; Files = $fileCount }
}

if ($errors.Count -gt 0) {
    Write-Host ''
    Write-Host '=== 校验失败（不产出任何产物）==='
    foreach ($e in $errors) { Write-Host ("    - " + $e) -ForegroundColor Red }
    exit 1
}

if ($Verify) {
    Write-Host ''
    Write-Host ("校验通过：{0} 个插件可分发（-Verify 模式，未产出产物）" -f $resolved.Count) -ForegroundColor Green
    exit 0
}

# ---------------------------------------------------------------------------
Write-Host '[3/3] 打包 ...'
Add-Type -AssemblyName System.IO.Compression | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem | Out-Null

if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir | Out-Null }

function New-PluginZip([string]$pluginDir, [string]$zipPath) {
    if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
    $fs = [System.IO.File]::Open($zipPath, [System.IO.FileMode]::CreateNew)
    try {
        $zip = New-Object System.IO.Compression.ZipArchive($fs, [System.IO.Compression.ZipArchiveMode]::Create)
        try {
            $files = Get-ChildItem -Path $pluginDir -Recurse -File |
                Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' } | Sort-Object FullName
            foreach ($f in $files) {
                # zip 内平铺（不含插件目录名本身）：宿主解包后根目录就是 plugin.json 所在层
                $rel = $f.FullName.Substring($pluginDir.Length + 1).Replace('\', '/')
                [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                    $zip, $f.FullName, $rel, [System.IO.Compression.CompressionLevel]::Optimal)
            }
        } finally { $zip.Dispose() }
    } finally { $fs.Dispose() }
}

$indexEntries = @()
foreach ($item in $resolved) {
    $cfg = $item.Cfg
    $zipName = "$($cfg.id)-$($cfg.version).zip"
    $zipPath = Join-Path $OutDir $zipName
    New-PluginZip $item.Dir $zipPath

    $hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLower()
    $size = (Get-Item -LiteralPath $zipPath).Length
    Write-Host ("    {0}  {1} B  sha256={2}" -f $zipName, $size, $hash.Substring(0, 16) + '…')

    $downloadUrl = $zipName
    if ($BaseUrl) { $downloadUrl = $BaseUrl.TrimEnd('/') + '/' + $zipName }

    # nameI18n 缺省时给空对象（`$null` 在索引里是脏数据：消费方要额外判空）
    $nameI18n = @{}
    if ($null -ne $cfg.nameI18n) { $nameI18n = $cfg.nameI18n }

    $indexEntries += [ordered]@{
        id             = $cfg.id
        name           = $cfg.name
        nameI18n       = $nameI18n
        version        = $cfg.version
        description    = $cfg.description
        author         = $cfg.author
        mode           = $cfg.mode
        apiVersion     = $cfg.apiVersion
        minHostVersion = $cfg.minHostVersion
        permissions    = @($cfg.permissions)
        file           = $zipName
        url            = $downloadUrl
        sha256         = $hash
        sizeBytes      = $size
    }

    # sample 通道：随安装包分发（离线可用）
    if (@($item.Entry.channels) -contains 'sample') {
        if (-not (Test-Path $SampleDir)) { New-Item -ItemType Directory -Path $SampleDir | Out-Null }
        $sampleTarget = Join-Path $SampleDir $cfg.id
        if (Test-Path $sampleTarget) { Remove-Item -LiteralPath $sampleTarget -Recurse -Force }
        Copy-Item -LiteralPath $item.Dir -Destination $sampleTarget -Recurse
        Write-Host ("      → 随包样例：{0}" -f $sampleTarget.Substring($Root.Length + 1))
    }
}

$index = [ordered]@{
    schemaVersion = 1
    generatedAt   = (Get-Date -Format 'yyyy-MM-ddTHH:mm:sszzz')
    baseUrl       = if ($BaseUrl) { $BaseUrl } else { '' }
    plugins       = $indexEntries
}
$indexPath = Join-Path $OutDir 'market-index.json'
[System.IO.File]::WriteAllText($indexPath, (($index | ConvertTo-Json -Depth 6) + "`n"), (New-Object System.Text.UTF8Encoding($false)))
Write-Host ("    市场索引：{0}" -f $indexPath.Substring($Root.Length + 1))

Write-Host ''
Write-Host ("完成：{0} 个插件已产出（issue #196；上架步骤见 docs/plugins.md「上架与分发」）" -f $indexEntries.Count) -ForegroundColor Green
exit 0
