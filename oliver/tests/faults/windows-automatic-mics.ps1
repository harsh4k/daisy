param([switch]$LiveCapture, [switch]$LocalWakeModel)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Add-Type -AssemblyName System.Speech
Add-Type -AssemblyName System.Net.Http
Add-Type -AssemblyName System.Web.Extensions
$sources = @((Get-ChildItem -LiteralPath (Join-Path $root 'apps/windows-voice') -Filter '*.cs' -File).FullName)
$sources += Join-Path $PSScriptRoot 'automatic_mic_checks.cs'
$sources += Join-Path $PSScriptRoot 'live_mic_checks.cs'
$sources += Join-Path $PSScriptRoot 'desktop_speech_checks.cs'
$sources += Join-Path $PSScriptRoot 'desktop_conversation_checks.cs'
$sources += Join-Path $PSScriptRoot 'desktop_rapid_voice_checks.cs'
$sources += Join-Path $PSScriptRoot 'desktop_rapid_voice_stream.cs'
$sources += Join-Path $PSScriptRoot 'voice_regression_checks.cs'
$sources += Join-Path $PSScriptRoot 'desktop_assistant_checks.cs'
Add-Type -Path $sources -ReferencedAssemblies 'System', 'System.Core', 'System.Speech', 'System.Net.Http', 'System.Web.Extensions'
[Oliver.Voice.VoiceRegressionChecks]::Run($(if ($LocalWakeModel) { $root } else { $null }))
Write-Output 'PASS raw capture default, delayed first-turn speech extension, brain context, and warm-worker playback guard.'
[Oliver.Voice.AutomaticMicChecks]::Selection()
Write-Output 'PASS quiet, louder, disconnected and empty microphone routing.'
[Oliver.Voice.AutomaticMicChecks]::DesktopCommandRouting()
Write-Output 'PASS manual Listen uses the selected Windows input; wake commands keep automatic routing.'
[Oliver.Voice.DesktopConversationChecks]::Run()
[Oliver.Voice.DesktopAssistantChecks]::Run()
Write-Output 'PASS voice reply precedes the app action, capture resumes, and spoken stop ends the session.'
[Oliver.Voice.AutomaticMicChecks]::PcmRecognition()
Write-Output 'PASS wake phrase recognition from the same PCM format used by the microphone router.'
if ($LocalWakeModel) {
    & (Join-Path $root '.expo/voice-env/Scripts/python.exe') -B (Join-Path $PSScriptRoot 'windows-wake-address.py')
    if ($LASTEXITCODE -ne 0) { throw 'Wake address recovery failed.' }
    [Oliver.Voice.AutomaticMicChecks]::QuietWakeConfirmation($root)
    Write-Output 'PASS quiet Oliver wakes, quiet unrelated speech does not.'
    [Oliver.Voice.AutomaticMicChecks]::LocalWakeConfirmation($root)
    Write-Output 'PASS the local wake verifier accepts the phrase and rejects similar or embedded speech.'
    [Oliver.Voice.DesktopSpeechChecks]::Run($root)
    Write-Output 'PASS quiet speech reaches the Notepad and Calculator review; conversation and silence do not.'
}
if ($LiveCapture) {
    $count = [Oliver.Voice.AutomaticMicChecks]::LiveCapture()
    Write-Output "PASS $count Windows capture input(s), with live audio reaching the routed stream."
    [Oliver.Voice.AutomaticMicChecks]::LiveCaptureKeepsBacklog()
    Write-Output 'PASS the Windows input retained the audio received while recognition was busy.'
    [Oliver.Voice.AutomaticMicChecks]::LiveRecognitionCancellation()
    Write-Output 'PASS Windows recognition starts and cancels with both automatic and selected microphone input.'
}
