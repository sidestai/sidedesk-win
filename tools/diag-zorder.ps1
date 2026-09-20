# 诊断（issue #35）：SideDesk with-bars 进程窗口 topmost 状态 + 系统中四边顶满主屏的窗口（自查误报候选）
# 用法：powershell -File tools/diag-zorder.ps1 [-Pid <sideDeskPid>]（省略则自动找）
param(
    [int]$TargetPid = 0
)

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class W {
  public delegate bool Cb(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(Cb f, IntPtr l);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int m);
  public struct R { public int L,T,Rt,B; }
}
"@

if ($TargetPid -eq 0) {
    $sd = Get-Process SideDesk -ErrorAction Stop | Select-Object -First 1
    if (-not $sd) { Write-Host "SideDesk 未运行"; exit 1 }
    $TargetPid = $sd.Id
}
Write-Host "=== SideDesk pid=$TargetPid 可见窗口 ==="
[W]::EnumWindows({ param($h,$l)
    $p = 0
    [W]::GetWindowThreadProcessId($h, [ref]$p) | Out-Null
    if ($p -eq $TargetPid -and [W]::IsWindowVisible($h)) {
        $r = New-Object W+R; [W]::GetWindowRect($h, [ref]$r) | Out-Null
        $ex = [W]::GetWindowLong($h, -20)
        $topmost = ($ex -band 8) -ne 0
        Write-Host ("SD hwnd={0} topmost={1} rect=({2},{3},{4},{5})" -f $h, $topmost, $r.L, $r.T, $r.Rt, $r.B)
    }
    return $true
}, [IntPtr]::Zero) | Out-Null

Add-Type -AssemblyName System.Windows.Forms
$mon = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
Write-Host "=== 主屏 $($mon.Width)x$($mon.Height) 四边顶满的可见窗口（自查会判全屏的候选） ==="
[W]::EnumWindows({ param($h,$l)
    if ([W]::IsWindowVisible($h)) {
        $r = New-Object W+R; [W]::GetWindowRect($h, [ref]$r) | Out-Null
        if ($r.L -le 8 -and $r.Rt -ge ($mon.Width - 8) -and $r.T -le 8 -and $r.B -ge ($mon.Height - 8)) {
            $sb = New-Object System.Text.StringBuilder 64; [W]::GetClassName($h, $sb, 64) | Out-Null
            $p = 0; [W]::GetWindowThreadProcessId($h, [ref]$p) | Out-Null
            $proc = (Get-Process -Id $p -ErrorAction SilentlyContinue).ProcessName
            Write-Host ("FULL hwnd={0} class='{1}' proc={2} rect=({3},{4},{5},{6})" -f $h, $sb, $proc, $r.L, $r.T, $r.Rt, $r.B)
        }
    }
    return $true
}, [IntPtr]::Zero) | Out-Null
