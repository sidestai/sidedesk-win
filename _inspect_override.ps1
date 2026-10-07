$j = Get-Content '[redacted-local-path]' -Raw -Encoding UTF8 | ConvertFrom-Json
foreach ($p in $j.PSObject.Properties) {
  Write-Output ("{0}: {1} keys" -f $p.Name, $p.Value.PSObject.Properties.Count)
}
Write-Output '--- last 3 of pt-BR ---'
$pbr = $j.'pt-BR'
$pbr.PSObject.Properties | Select-Object -Last 3 | ForEach-Object { Write-Output ("{0} = {1}" -f $_.Name, $_.Value) }
