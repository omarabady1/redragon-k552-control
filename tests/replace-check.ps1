# Checks reopening, exiting and replacing an older running version. Uses copies named krtest.exe,
# so a copy the person has open is never touched.
param([Parameter(Mandatory)][string]$VeryOld, [Parameter(Mandatory)][string]$Older, [Parameter(Mandatory)][string]$New)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type 'using System; using System.Runtime.InteropServices; public class Msg { [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l); }'
$Auto = [Windows.Automation.AutomationElement]
$dir = Join-Path $env:TEMP ('kr-replace-' + [guid]::NewGuid().ToString('N'))
$i = 0; $exe = foreach ($f in $VeryOld, $Older, $New) { $i++; New-Item -ItemType Directory "$dir\$i" | Out-Null; Copy-Item $f "$dir\$i\krtest.exe"; "$dir\$i\krtest.exe" }
$started = @()
function Launch($n) { $p = Start-Process $exe[$n] -ArgumentList "--test `"$dir\settings.json`"" -PassThru; $script:started += $p; $p }
function In-Window($p, $prop, $v) { $p.Refresh(); $Auto::FromHandle($p.MainWindowHandle).FindFirst('Descendants', (New-Object Windows.Automation.PropertyCondition $prop, $v)) }
function Click-El($e) { $e.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
try {
    $a = Launch 1; Start-Sleep 2; $b = Launch 2; $gone = $a.WaitForExit(6000); Start-Sleep 2
    "New version replaces the older one by itself: $($gone -and -not $b.HasExited)"
    $c = Launch 2; "Opening the same version again only shows it: $($c.WaitForExit(4000) -and -not $b.HasExited)"
    Click-El (In-Window $b $Auto::AutomationIdProperty 'ExitApp'); "Exit button quits: $($b.WaitForExit(4000))"
    $o = Launch 0; Start-Sleep 2; $n = Launch 2; Start-Sleep 6
    $yes = In-Window $n $Auto::AutomationIdProperty '6'
    "Asks before closing a version that can't quit by itself: $([bool]$yes -and -not $o.HasExited)"
    $n.Refresh(); [void][Msg]::PostMessage($n.MainWindowHandle, 0x111, [IntPtr]6, [IntPtr]::Zero) # presses Yes
    $gone = $o.WaitForExit(5000); Start-Sleep 3; $n.Refresh()
    "After Yes, the new version opens: $($gone -and -not $n.HasExited -and [bool](In-Window $n $Auto::AutomationIdProperty 'ExitApp'))"
} finally { foreach ($p in $started) { if (-not $p.HasExited) { $p.Kill(); $p.WaitForExit() } }; Remove-Item -Recurse -Force $dir }
