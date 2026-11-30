$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Add-Type -AssemblyName System.Speech,System.Net.Http,System.Web.Extensions
$sources = (Get-ChildItem -LiteralPath (Join-Path $root 'apps/windows-voice') -Filter '*.cs' -File).FullName
$types = Add-Type -Path $sources -ReferencedAssemblies 'System','System.Core','System.Speech','System.Net.Http','System.Web.Extensions' -PassThru
$access = [Reflection.BindingFlags]'Static,NonPublic'
$match = ($types | Where-Object FullName -eq 'Oliver.Voice.DesktopWindowClose').GetMethod('Matches',$access).Invoke($null,[object[]]@('Calculator'))
$visible = ($types | Where-Object FullName -eq 'Oliver.Voice.DesktopWindows').GetMethod('WindowsForClose',$access)
$voice = [Activator]::CreateInstance(($types | Where-Object FullName -eq 'Oliver.Voice.VoiceConversation'),[object[]]@($null))
$stop = [Threading.CancellationToken]::None

function CurrentWindows {
    $visible.Invoke($null,[object[]]@($match))
}

if (@(CurrentWindows).Count) { throw 'Close your existing Calculator windows before running the isolated fixture.' }
foreach ($turn in 1..2) {
    $open = $voice.Reply('Could you open Calculator for me?', $stop)
    if ($open.Speech -ne 'Opening Calculator.' -or !$open.AfterSpeech -or $open.AfterSpeech.Invoke($stop)) {
        throw 'Oliver did not launch the registered Calculator app.'
    }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        $windows = @(CurrentWindows)
        if (!$windows.Count) { Start-Sleep -Milliseconds 80 }
    } while (!$windows.Count -and $clock.ElapsedMilliseconds -lt 6500)
    if ($windows.Count -ne 1) { throw "Expected one user-facing Calculator window, got $($windows.Count)." }
    $close = $voice.Reply('Could you close Calculator for me?', $stop)
    if (!$close.AfterSpeech -or $close.AfterSpeech.Invoke($stop)) { throw "Oliver could not close the Calculator fixture. $($close.Speech)" }
    $clock.Restart()
    do {
        $openWindows = @(CurrentWindows)
        if ($openWindows.Count) { Start-Sleep -Milliseconds 80 }
    } while ($openWindows.Count -and $clock.ElapsedMilliseconds -lt 1500)
    if ($openWindows.Count) { throw 'Calculator still had a user-facing window after the close request.' }
    Write-Output "PASS launch and normal close of Calculator ($turn of 2)."
}
