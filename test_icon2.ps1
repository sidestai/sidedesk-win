Add-Type -AssemblyName System.Drawing
$target = "C:\Program Files (x86)\Beyond Compare 3\BCompare.exe"

# 收集一批其他 exe 用于制造并发提取风暴
$others = Get-ChildItem -Path "C:\Program Files","C:\Program Files (x86)","C:\Windows\System32" -Filter *.exe -Recurse -ErrorAction SilentlyContinue |
    Select-Object -First 300 -ExpandProperty FullName

Write-Output ("others count: " + $others.Count)

$nullCount = 0
$lock = New-Object System.Object
$jobs = @()
foreach ($p in $others) {
    $jobs += [System.Threading.Tasks.Task]::Run({
        param($path)
        try {
            $ic = [System.Drawing.Icon]::ExtractAssociatedIcon($path)
            if ($ic -eq $null) { }
        } catch { }
    }.GetNewClosure(), $p)
}
# 同时对目标文件反复提取，模拟刚添加时命中的时机
$targetJobs = @()
for ($i = 0; $i -lt 20; $i++) {
    $targetJobs += [System.Threading.Tasks.Task]::Run({
        param($path)
        try {
            $ic = [System.Drawing.Icon]::ExtractAssociatedIcon($path)
            if ($ic -eq $null) {
                lock ($nullCount) { $script:nullCount++ }
            }
        } catch {
            lock ($nullCount) { $script:nullCount++ }
        }
    }.GetNewClosure(), $target)
}
[System.Threading.Tasks.Task]::WaitAll($jobs + $targetJobs)
Write-Output ("target null count under storm: " + $nullCount + " / 20")
