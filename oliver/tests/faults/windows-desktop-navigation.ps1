$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Add-Type -AssemblyName System.Speech,System.Net.Http,System.Web.Extensions
$sources = @((Get-ChildItem -LiteralPath (Join-Path $root 'apps/windows-voice') -Filter '*.cs' -File).FullName)
$sources += Join-Path $PSScriptRoot 'desktop_navigation_checks.cs'
$sources += Join-Path $PSScriptRoot 'desktop_system_checks.cs'
$sources += Join-Path $PSScriptRoot 'desktop_loom_checks.cs'
Add-Type -Path $sources -ReferencedAssemblies 'System','System.Core','System.Speech','System.Net.Http','System.Web.Extensions'
[Oliver.Voice.DesktopNavigationChecks]::Run()
Write-Output 'PASS natural browser tabs, Steam library follow-up, game ambiguity, manifest validation, greetings and session reset.'
[Oliver.Voice.DesktopSystemChecks]::Run()
Write-Output 'PASS volume, mute, brightness, and two-step power confirmation/cancellation/expiry.'
Write-Output ([Oliver.Voice.DesktopSystemChecks]::Probe())
[Oliver.Voice.DesktopLoomChecks]::Run()
Write-Output 'PASS Loom status/mail routing, malformed JSON, untrusted path, oversized response and timeout guards.'
Write-Output ([Oliver.Voice.DesktopLoomChecks]::ProbeLiveReadOnly())
