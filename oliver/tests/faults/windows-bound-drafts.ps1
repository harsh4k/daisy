param([switch]$DesktopFixture, [string]$ArtifactDirectory)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Add-Type -AssemblyName System.Speech
Add-Type -AssemblyName System.Net.Http
Add-Type -AssemblyName System.Web.Extensions
$sources = @((Get-ChildItem -LiteralPath (Join-Path $root 'apps/windows-voice') -Filter '*.cs' -File).FullName)
$sources += Join-Path $PSScriptRoot 'desktop_bound_drafts_checks.cs'
Add-Type -Path $sources -ReferencedAssemblies 'System', 'System.Core', 'System.Speech', 'System.Net.Http', 'System.Web.Extensions'
[Oliver.Voice.DesktopBoundDraftsChecks]::Run()
Write-Output 'PASS named Discord drafts, trusted Claude routes, wrong-target rejection and cancellation.'
if (!$DesktopFixture) { return }

if (!$ArtifactDirectory) { $ArtifactDirectory = Join-Path $env:TEMP ('oliver-bound-drafts-' + [guid]::NewGuid().ToString('N')) }
New-Item -ItemType Directory -Path $ArtifactDirectory | Out-Null
Add-Type -AssemblyName PresentationFramework
Add-Type -AssemblyName PresentationCore
Add-Type -AssemblyName WindowsBase
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Xaml
$references = @('System', 'System.Core', [Windows.Window].Assembly.Location, [Windows.Media.Visual].Assembly.Location,
    [Windows.DependencyObject].Assembly.Location, [Windows.Automation.ControlType].Assembly.Location,
    [System.Xaml.XamlReader].Assembly.Location)
$discord = Join-Path $ArtifactDirectory 'discord.exe'
Add-Type -Path (Join-Path $PSScriptRoot 'desktop_bound_drafts_fixture.cs') -ReferencedAssemblies $references `
    -OutputAssembly $discord -OutputType WindowsApplication
$claude = Join-Path $ArtifactDirectory 'claude.exe'
Copy-Item -LiteralPath $discord -Destination $claude
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class OliverDraftFixtureDesktop
{
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    public static bool IsForeground(int expected)
    {
        uint current;
        GetWindowThreadProcessId(GetForegroundWindow(), out current);
        return current == expected;
    }
}
'@

function Test-Fixture([string]$executable, [string]$kind) {
    $directory = Join-Path $ArtifactDirectory $kind
    New-Item -ItemType Directory -Path $directory | Out-Null
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = $executable
    $start.Arguments = '"' + $directory + '"' + $(if ($kind -eq 'claude') { ' claude' })
    $process = [Diagnostics.Process]::Start($start)
    try {
        $ready = [Diagnostics.Stopwatch]::StartNew()
        while ($ready.ElapsedMilliseconds -lt 4000 -and ![OliverDraftFixtureDesktop]::IsForeground($process.Id)) {
            $process.Refresh()
            if ($process.HasExited) { throw "$kind fixture exited during startup." }
            if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
                [void][OliverDraftFixtureDesktop]::SetForegroundWindow($process.MainWindowHandle)
            }
            Start-Sleep -Milliseconds 120
        }
        if (![OliverDraftFixtureDesktop]::IsForeground($process.Id)) { throw "$kind fixture could not take foreground." }
        if ($kind -eq 'discord') { [Oliver.Voice.DesktopBoundDraftsChecks]::RunDiscordWindow($directory) }
        else { [Oliver.Voice.DesktopBoundDraftsChecks]::RunClaudeWindow($directory) }
    }
    finally {
        if (!$process.HasExited -and (!$process.CloseMainWindow() -or !$process.WaitForExit(2000))) { $process.Kill() }
        $process.Dispose()
    }
}

Test-Fixture $discord 'discord'
Test-Fixture $claude 'claude'
Write-Output 'PASS Windows UI Automation drafts into the exact fixture composer, preserves an existing draft, and refuses a stale recipient.'
