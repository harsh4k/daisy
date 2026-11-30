param([int]$Panel, [int]$Browser, [string]$Brave, [string]$Profile, [int]$Port, [int]$Turns)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Add-Type -AssemblyName System.Speech,System.Net.Http,System.Web.Extensions,UIAutomationClient,UIAutomationTypes
$sources = @((Get-ChildItem -LiteralPath (Join-Path $root 'apps/windows-voice') -Filter '*.cs' -File).FullName)
$sources += Join-Path $PSScriptRoot 'native_voice_budget_turn.cs'
$assemblies = @('System', 'System.Core', 'System.Speech', 'System.Net.Http', 'System.Web.Extensions')
$assemblies += [Windows.Automation.AutomationElement].Assembly.Location
$assemblies += [Windows.Automation.ControlType].Assembly.Location
Add-Type -Path $sources -ReferencedAssemblies ($assemblies | Select-Object -Unique)
[Oliver.Voice.NativeVoiceBudgetTurn]::Run($root, $Panel, $Browser, $Brave, $Profile, $Port, $Turns)
