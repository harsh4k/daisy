[CmdletBinding()]
param(
    [switch]$TaskMode,
    [string]$TaskOrigin = 'http://127.0.0.1:17880',
    [string]$ExecutorId,
    [switch]$Quiet,
    [switch]$DaisyBridge,
    [switch]$Conversation,
    [switch]$Wake,
    [switch]$ConfigureDaisy
)

$ErrorActionPreference = 'Stop'

if ($PSVersionTable.PSEdition -ne 'Desktop') {
    throw 'Run Oliver voice with Windows PowerShell (powershell.exe).'
}

$tasks = $null
$secret = $null
try {
    Add-Type -AssemblyName System.Speech
    Add-Type -AssemblyName System.Net.Http
    Add-Type -AssemblyName System.Web.Extensions
    $sources = (Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File).FullName
    Add-Type -Path $sources -ReferencedAssemblies 'System.Speech', 'System.Net.Http', 'System.Web.Extensions'
    $checkout = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    if ($DaisyBridge -or $ConfigureDaisy) {
        if ($TaskMode -or ($DaisyBridge -and $ConfigureDaisy)) {
            throw 'Choose either Daisy or console task mode.'
        }
        . (Join-Path $PSScriptRoot 'DaisyClientSettings.ps1')
        if ($ConfigureDaisy) {
            Set-DaisyClientSettings $TaskOrigin $ExecutorId
        } else {
            [Console]::InputEncoding = [Text.UTF8Encoding]::new($false)
            [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
            $connection = Get-DaisyClientSettings
            [Oliver.Voice.DesktopVoice]::Run($connection.Origin, $connection.Token, $connection.Executor,
                $Wake.IsPresent, $checkout, $Conversation.IsPresent)
        }
        return
    }
    if ($TaskMode) {
        if ([Console]::IsInputRedirected) {
            throw 'Task mode requires an interactive Windows terminal.'
        }
        $secret = Read-Host 'Paste the Oliver owner-client credential' -AsSecureString
        $credential = [System.Net.NetworkCredential]::new('', $secret)
        try {
            $tasks = [Oliver.Voice.VoiceTasks]::new($TaskOrigin, $credential.Password, $ExecutorId)
        } finally {
            $credential = $null
        }
    }
    [Oliver.Voice.WindowsListener]::Run($tasks, $Quiet.IsPresent, $checkout)
} catch {
    if ($DaisyBridge -and !$ConfigureDaisy) {
        [Console]::Out.WriteLine('{"v":1,"type":"error","session":"","action":"","text":"Oliver could not start. Check the Windows speech setup and Oliver desktop connection."}')
        return
    }
    $reason = if ($_.Exception.InnerException) { $_.Exception.InnerException.Message } else { $_.Exception.Message }
    throw "Oliver voice stopped. $reason"
} finally {
    if ($null -ne $tasks) { $tasks.Dispose() }
    if ($null -ne $secret) { $secret.Dispose() }
}
