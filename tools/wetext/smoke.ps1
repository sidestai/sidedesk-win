# Probe 2: positives, negatives/idioms, and whether PUA sentinels survive ITN
# (the mask/unmask mitigation depends on that).
# Pure ASCII source; Chinese comes from UTF-8 data files; results go to a
# UTF-8 output file so the console codepage can't mangle them.
param([string]$dir = (Join-Path $PSScriptRoot '..\..\src\SideDesk\resources\itn'),
      [string]$casesFile = (Join-Path $PSScriptRoot 'smoke-cases.txt'))

$ErrorActionPreference = 'Stop'
$dll = Join-Path $dir 'wetext_processor_c.dll'
if (-not (Test-Path $dll)) { Write-Host "DLL_NOT_FOUND: $dll"; exit 1 }

$src = @"
using System;
using System.Runtime.InteropServices;
public static class WeText2 {
  [DllImport(@"$dll", CallingConvention = CallingConvention.Cdecl)]
  public static extern IntPtr wetext_create_processor(byte[] tagger, byte[] verbalizer);
  [DllImport(@"$dll", CallingConvention = CallingConvention.Cdecl)]
  public static extern void wetext_destroy_processor(IntPtr h);
  [DllImport(@"$dll", CallingConvention = CallingConvention.Cdecl)]
  public static extern IntPtr wetext_normalize(IntPtr h, byte[] input);
  [DllImport(@"$dll", CallingConvention = CallingConvention.Cdecl)]
  public static extern void wetext_free_string(IntPtr s);
}
"@
Add-Type -TypeDefinition $src -Language CSharp

function Utf8Z([string]$s) {
  $b = [System.Text.Encoding]::UTF8.GetBytes($s)
  $z = New-Object byte[] ($b.Length + 1)
  [Array]::Copy($b, $z, $b.Length)
  return ,$z
}
function PtrUtf8([IntPtr]$p) {
  if ($p -eq [IntPtr]::Zero) { return '<NULL>' }
  $len = 0
  while ([System.Runtime.InteropServices.Marshal]::ReadByte($p, $len) -ne 0) { $len++ }
  $bytes = New-Object byte[] $len
  [System.Runtime.InteropServices.Marshal]::Copy($p, $bytes, 0, $len)
  return [System.Text.Encoding]::UTF8.GetString($bytes)
}
function Esc([string]$s) {
  $sb = New-Object System.Text.StringBuilder
  foreach ($ch in $s.ToCharArray()) {
    $c = [int]$ch
    if ($c -lt 128) { [void]$sb.Append($ch) }
    else { [void]$sb.Append(('\u{0:X4}' -f $c)) }
  }
  return $sb.ToString()
}

$h = [WeText2]::wetext_create_processor((Utf8Z (Join-Path $dir 'zh_itn_tagger.fst')), (Utf8Z (Join-Path $dir 'zh_itn_verbalizer.fst')))
if ($h -eq [IntPtr]::Zero) { Write-Host 'CREATE_NULL'; exit 1 }

$lines = New-Object System.Collections.Generic.List[string]
$cases = [System.IO.File]::ReadAllLines($casesFile, [System.Text.Encoding]::UTF8)
foreach ($c in $cases) {
  if ([string]::IsNullOrWhiteSpace($c)) { continue }
  $p = [WeText2]::wetext_normalize($h, (Utf8Z $c))
  $out = PtrUtf8 $p
  if ($p -ne [IntPtr]::Zero) { [WeText2]::wetext_free_string($p) }
  $lines.Add(("IN  {0}`nOUT {1}`n    same={2}" -f (Esc $c), (Esc $out), ($c -eq $out)))
}

# Sentinel survival: private-use area chars must pass through untouched or the
# mask/unmask mitigation is impossible. Chinese comes from a data file where
# {S} stands for U+E000 (source stays ASCII).
$lines.Add('--- sentinel survival / masking ---')
$sent = [string][char]0xE000
foreach ($probe in @([char]0xE000, [char]0xE001, [char]0xE002)) {
  $s = "a$probe" + 'b'
  $p = [WeText2]::wetext_normalize($h, (Utf8Z $s))
  $out = PtrUtf8 $p
  if ($p -ne [IntPtr]::Zero) { [WeText2]::wetext_free_string($p) }
  $lines.Add(("probe {0} : in=[{1}] out=[{2}] survived={3}" -f ('\u{0:X4}' -f [int]$probe), (Esc $s), (Esc $out), ($out -eq $s)))
}

$maskCases = @()
foreach ($mc in $maskCases) {
  if ([string]::IsNullOrWhiteSpace($mc)) { continue }
  $input = $mc.Replace('{S}', $sent)
  $p = [WeText2]::wetext_normalize($h, (Utf8Z $input))
  $out = PtrUtf8 $p
  if ($p -ne [IntPtr]::Zero) { [WeText2]::wetext_free_string($p) }
  $lines.Add(("mask in=[{0}]`n     out=[{1}]`n     sentinel_kept={2}" -f (Esc $input), (Esc $out), ($out.Contains($sent))))
}

[WeText2]::wetext_destroy_processor($h)
[System.IO.File]::WriteAllLines((Join-Path $PSScriptRoot 'smoke-out.txt'), $lines, (New-Object System.Text.UTF8Encoding($false)))
Write-Host 'WROTE smoke-out.txt'
