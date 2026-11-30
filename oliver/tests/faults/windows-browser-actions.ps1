$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$sources = @((Get-ChildItem -LiteralPath (Join-Path $root 'apps/windows-voice') -Filter '*.cs' -File).FullName)
$sources += Join-Path $PSScriptRoot 'desktop_browser_checks.cs'
Add-Type -AssemblyName System.Speech, System.Net.Http, System.Web.Extensions
Add-Type -Path $sources -ReferencedAssemblies 'System', 'System.Core', 'System.Speech', 'System.Net.Http', 'System.Web.Extensions'
[Oliver.Voice.DesktopBrowserChecks]::Run()
Write-Output 'PASS chained and contextual browser commands, URL encoding, and trusted destination checks.'
