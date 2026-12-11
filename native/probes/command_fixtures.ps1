param([Parameter(Mandatory=$true)][string]$OutDir)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Speech
$speech = New-Object System.Speech.Synthesis.SpeechSynthesizer
try {
    $null = New-Item -ItemType Directory -Path $OutDir -Force
    $format = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, 'Sixteen', 'Mono')
    $voices = @($speech.GetInstalledVoices() | Where-Object {
        $_.Enabled -and $_.VoiceInfo.Culture.TwoLetterISOLanguageName -eq 'en'
    } | Select-Object -First 2)
    if ($voices.Count -lt 2) { throw 'The command check needs two English Windows voices.' }
    $phrases = [ordered]@{
        'yes-direct' = 'Oliver, open Notepad.'
        'yes-polite' = 'Oliver, can you open Notepad for me?'
        'yes-bring' = 'Oliver, pull up Notepad.'
        'no-wake' = 'Open Notepad.'
        'no-name' = 'Olivia, open Notepad.'
        'no-app' = 'Oliver, open Calculator.'
        'no-negation' = 'Oliver, do not open Notepad.'
        'no-mention' = 'I told Oliver to open Notepad.'
        'no-verb' = 'Oliver, close Notepad.'
        'other-alone' = 'Oliver.'
        'other-plus' = 'Oliver, open Notepad Plus Plus.'
        'other-background' = 'I probably wrote that in Notepad last week.'
    }
    for ($voice = 0; $voice -lt $voices.Count; $voice++) {
        $speech.SelectVoice($voices[$voice].VoiceInfo.Name)
        foreach ($key in $phrases.Keys) {
            foreach ($variation in 'normal','quiet','fast','slow') {
                if ($variation -eq 'normal' -and $key.StartsWith('other-')) { continue }
                $speech.Rate = switch ($variation) { 'fast' { 2 }; 'slow' { -2 }; default { 0 } }
                $speech.Volume = if ($variation -eq 'quiet') { 20 } else { 100 }
                try {
                    $speech.SetOutputToWaveFile((Join-Path $OutDir "$voice.$key.$variation.wav"), $format)
                    $speech.Speak($phrases[$key])
                } finally { $speech.SetOutputToNull() }
            }
        }
    }
} finally { $speech.Dispose() }
