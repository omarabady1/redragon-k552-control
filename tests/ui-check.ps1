# Opens the app with temporary settings, clicks through it, and saves pictures plus the resulting settings.
param([Parameter(Mandatory)][string]$Out)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $Out | Out-Null
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type 'using System; using System.Runtime.InteropServices; public class W { [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f); [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r); [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int t, bool p); [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr c); [DllImport("user32.dll")] public static extern void keybd_event(byte v, byte s, uint f, IntPtr e); public struct R { public int L,T,Rt,B; } }'
[void][W]::SetProcessDpiAwarenessContext([IntPtr](-4)) # full-size pictures on scaled monitors
$cfg = "$Out\settings.json"; if (Test-Path $cfg) { Remove-Item $cfg }
$A = [Windows.Automation.AutomationElement]
function Find-El($prop, $v) { $e = $script:win.FindFirst('Descendants', (New-Object Windows.Automation.PropertyCondition $prop, $v)); if (-not $e) { throw "Not found: $v" }; $e }
function ById($v) { Find-El $A::AutomationIdProperty $v }
function ByName($v) { Find-El $A::NameProperty $v }
function Click-El($e) { $e.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -m 120 }
function Toggle-El($e) { $e.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle(); Start-Sleep -m 120 }
function Choose($e) { $e.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep -m 120 }
function Set-Text($e, $t) { $e.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($t); Start-Sleep -m 120 }
function Pick($combo, $n) {
    $c = ById $combo; $x = $c.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern); $x.Expand(); Start-Sleep -m 300
    $cond = New-Object Windows.Automation.AndCondition (New-Object Windows.Automation.PropertyCondition $A::NameProperty, $n), (New-Object Windows.Automation.PropertyCondition $A::ControlTypeProperty, ([Windows.Automation.ControlType]::ListItem))
    Choose ($c.FindFirst('Descendants', $cond)); $x.Collapse(); Start-Sleep -m 120
}
function Key-Down($vk, $scan = 0) { [W]::keybd_event($vk, $scan, 0, [IntPtr]::Zero); Start-Sleep -m 60 }
function Key-Up($vk, $scan = 0) { [W]::keybd_event($vk, $scan, 2, [IntPtr]::Zero); Start-Sleep -m 60 }
function Binding($key) { $script:json = Get-Content $cfg -Raw -Encoding UTF8 | ConvertFrom-Json; $json.Profiles[0].Bindings | Where-Object Key -eq $key }
function Shot($n) {
    $r = New-Object W+R; [void][W]::GetWindowRect($p.MainWindowHandle, [ref]$r); $b = New-Object Drawing.Bitmap ($r.Rt - $r.L), ($r.B - $r.T)
    $g = [Drawing.Graphics]::FromImage($b); $dc = $g.GetHdc(); [void][W]::PrintWindow($p.MainWindowHandle, $dc, 2); $g.ReleaseHdc($dc); $b.Save("$Out\$n.png"); $g.Dispose(); $b.Dispose()
}
$p = Start-Process "$PSScriptRoot\..\Redragon K552 Control.exe" -ArgumentList "--test `"$cfg`"" -PassThru
try {
    Start-Sleep 3; $p.Refresh(); $win = $A::FromHandle($p.MainWindowHandle)
    Shot '1-start'
    Choose (ById 'TypeKeys'); Pick 'Special' 'Mute'
    Click-El (ByName 'F1'); Choose (ById 'TypeOpen'); Set-Text (ById 'Target') 'https://www.youtube.com/'
    Click-El (ByName 'ScrLk'); Choose (ById 'TypeOff')
    Click-El (ByName 'F9'); Choose (ById 'TypeMacro'); Shot '2-macro'
    Click-El (ByName 'F2'); Choose (ById 'TypeText'); Set-Text (ById 'Text') 'My address, line one'
    Start-Sleep -m 900; Shot '3-set'
    Get-Content $cfg -Encoding UTF8
    # a second action type that isn't filled in must not wipe the saved one
    Choose (ById 'TypeMacro'); Start-Sleep -m 700
    'Text kept while macro is empty: ' + ((Get-Content $cfg -Raw -Encoding UTF8) -match 'My address')
    # keys pressed while capturing or recording are caught by the app
    Click-El (ByName 'F3'); Choose (ById 'TypeKeys'); Click-El (ById 'Capture')
    Key-Down 0xA2 0x1D; Key-Down 0x7C; Key-Up 0x7C; Key-Up 0xA2 0x1D; Start-Sleep -m 700
    'Captured shortcut Ctrl + F13: ' + ((Binding 'f3').Action.Mods -eq 1 -and (Binding 'f3').Action.Key -eq 'f13')
    Click-El (ByName 'F4'); Choose (ById 'TypeMacro'); Click-El (ById 'Record')
    Key-Down 0x7D; Key-Up 0x7D; Key-Down 0xA2 0x1D; Key-Down 0x7E; Key-Up 0x7E; Key-Up 0xA2 0x1D
    Click-El (ById 'Record'); Toggle-El (ById 'Repeat'); Start-Sleep -m 700
    'Recorded macro, 6 steps, repeating: ' + ((Binding 'f4').Action.Steps.Count -eq 6 -and (Binding 'f4').Action.Repeat); '  steps: ' + ((Binding 'f4').Action.Steps.ForEach({ $(if ($_.Up) { '-' } else { '+' }) + $_.Key }) -join ' ') + '  repeat: ' + (Binding 'f4').Action.Repeat; Shot '4-recorded'
    Toggle-El (ById 'ModCtrl'); Click-El (ByName 'Ctrl + F4'); Choose (ById 'TypeOff'); Start-Sleep -m 700
    'Ctrl + F4 is separate from F4: ' + (@(Binding 'f4').Count -eq 2); Toggle-El (ById 'ModCtrl')
    Click-El (ByName 'F5'); Choose (ById 'TypeMacro'); Click-El (ById 'Record'); Key-Down 0x7D; Key-Up 0x7D; Toggle-El (ById 'ModCtrl'); Start-Sleep -m 700
    'Interrupted recording stays on F5: ' + (@(Binding 'f5').Count -eq 1 -and (Binding 'f5').Mods -eq 0); Toggle-El (ById 'ModCtrl')
    # combos with ordinary keys, and the Fn panel
    Click-El (ById 'FindKey'); Key-Down 0x91 0x46; Key-Down 0x7B 0x58; Key-Up 0x7B 0x58; Key-Up 0x91 0x46; Start-Sleep -m 400
    'Combo picked by pressing it: ' + ((ById 'KeyName').Current.Name -eq 'ScrLk + F12')
    Choose (ById 'TypeKeys'); Click-El (ById 'Capture'); Key-Down 0xA2 0x1D; Key-Down 0x7C; Key-Down 0x7D; Key-Up 0x7D; Key-Up 0x7C; Key-Up 0xA2 0x1D; Start-Sleep -m 700
    $b = Binding 'f12'; 'Combo saved, sends several keys: ' + ($b.Held -join '+') + ' > ' + $b.Action.Mods + ':' + ($b.Action.With -join '+') + ':' + $b.Action.Key; Shot '5-combo'
    Click-El (ByName 'Fn'); Shot '5-fn'; Click-El (ById 'FnMenu'); Click-El (ByName 'Menu + K'); Choose (ById 'TypeText'); Set-Text (ById 'Text') 'hello'; Start-Sleep -m 700
    'Menu as Fn: ' + ((Binding 'k').Held -join '+'); Shot '5-menu'
    (ById 'HeldKeys').GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand(); Start-Sleep -m 300; (ById 'HeldKeys').GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
    Pick 'HeldKeys' 'No other key'; Start-Sleep -m 200
    # rules for one app
    Click-El (ById 'AddProfile'); Start-Sleep -m 1500
    $dlg = $win.FindFirst('Children', (New-Object Windows.Automation.PropertyCondition $A::NameProperty, 'Add an app'))
    $item = $dlg.FindFirst('Descendants', (New-Object Windows.Automation.PropertyCondition $A::ControlTypeProperty, ([Windows.Automation.ControlType]::ListItem)))
    Start-Sleep -m 200; Choose $item; Click-El ($dlg.FindFirst('Descendants', (New-Object Windows.Automation.PropertyCondition $A::NameProperty, 'Add'))); Start-Sleep -m 400
    $caps = $win.FindAll('Descendants', (New-Object Windows.Automation.PropertyCondition $A::ControlTypeProperty, ([Windows.Automation.ControlType]::Button))) | Where-Object { $_.Current.Name -like 'Caps Lock*' }
    Click-El $caps; Choose (ById 'TypeNormal'); Start-Sleep -m 700; [void](Binding 'x')
    'App rule saved: ' + ($json.Profiles.Count -eq 2 -and $json.Profiles[1].Bindings[0].Action.Type -eq 'normal'); Shot '5-app'
    # lighting page (simulated keyboard)
    Choose (ById 'TabLight'); Start-Sleep -m 400; Shot '7-light'
    Choose (ByName '5  Marquee'); (ById 'Brightness').GetCurrentPattern([Windows.Automation.RangeValuePattern]::Pattern).SetValue(2); (ById 'Speed').GetCurrentPattern([Windows.Automation.RangeValuePattern]::Pattern).SetValue(3)
    Start-Sleep -m 2700 # long enough for the page to read the settings back
    'Lighting changes stick: ' + ((ByName '5  Marquee').GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected -and (ById 'Brightness').GetCurrentPattern([Windows.Automation.RangeValuePattern]::Pattern).Current.Value -eq 2 -and (ById 'Speed').GetCurrentPattern([Windows.Automation.RangeValuePattern]::Pattern).Current.Value -eq 3)
    Shot '8-light-changed'; Choose (ById 'TabKeys')
    [void][W]::MoveWindow($p.MainWindowHandle, 40, 40, 700, 500, $true); Start-Sleep -m 400; Shot '6-small'
    $p.CloseMainWindow() | Out-Null; Start-Sleep -m 800; $p.Refresh(); 'Closing the window keeps it running: ' + (-not $p.HasExited)
} catch { $_ | Out-String; $_.ScriptStackTrace } finally { if (-not $p.HasExited) { $p.Kill() } }
