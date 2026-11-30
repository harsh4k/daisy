param([string]$Origin, [string]$Text, [switch]$Wake, [switch]$LocalApps)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Add-Type -AssemblyName System.Speech
Add-Type -AssemblyName System.Net.Http
Add-Type -AssemblyName System.Web.Extensions
$sources = @((Get-ChildItem -LiteralPath (Join-Path $root 'apps/windows-voice') -Filter '*.cs' -File).FullName)
$sources += Join-Path $PSScriptRoot 'daisy_voice_fixture.cs'
Add-Type -Path $sources -ReferencedAssemblies 'System.Speech', 'System.Net.Http', 'System.Web.Extensions'
[Console]::InputEncoding = [Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
[Oliver.Voice.DaisyVoiceFixture]::Run($Origin, $env:DAISY_BRIDGE_FIXTURE_TOKEN, $Text, $Wake.IsPresent, $LocalApps.IsPresent)
