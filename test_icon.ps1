Add-Type -AssemblyName System.Drawing
$path = "C:\Program Files (x86)\Beyond Compare 3\BCompare.exe"
$icon = [System.Drawing.Icon]::ExtractAssociatedIcon($path)
if ($icon -eq $null) { Write-Output "SINGLE: NULL" } else { Write-Output ("SINGLE: OK " + $icon.Width + "x" + $icon.Height) }
