Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @"
using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Collections.Concurrent;

public static class IconStormTest
{
    public static int Run(string target, List<string> others, int targetTrials)
    {
        int nullCount = 0;
        var all = new List<Task>();
        foreach (var p in others)
        {
            all.Add(Task.Run(() =>
            {
                try { using (var ic = Icon.ExtractAssociatedIcon(p)) { } } catch { }
            }));
        }
        for (int i = 0; i < targetTrials; i++)
        {
            all.Add(Task.Run(() =>
            {
                try
                {
                    using (var ic = Icon.ExtractAssociatedIcon(target))
                    {
                        if (ic == null) Interlocked.Increment(ref nullCount);
                    }
                }
                catch { Interlocked.Increment(ref nullCount); }
            }));
        }
        Task.WaitAll(all.ToArray());
        return nullCount;
    }
}
"@

$target = "C:\Program Files (x86)\Beyond Compare 3\BCompare.exe"
$others = Get-ChildItem -Path "C:\Program Files","C:\Program Files (x86)","C:\Windows\System32" -Filter *.exe -Recurse -ErrorAction SilentlyContinue |
    Select-Object -First 500 -ExpandProperty FullName
$othersList = New-Object 'System.Collections.Generic.List[string]'
$others | ForEach-Object { $othersList.Add($_) }
Write-Output ("others count: " + $othersList.Count)

for ($round = 1; $round -le 5; $round++) {
    $nulls = [IconStormTest]::Run($target, $othersList, 30)
    Write-Output ("round " + $round + ": target null/exception count = " + $nulls + " / 30")
}
