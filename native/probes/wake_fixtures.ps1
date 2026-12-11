param([Parameter(Mandatory=$true)][string]$OutDir)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Speech
$audio = New-Object System.Speech.Synthesis.SpeechSynthesizer
try {
    $null = New-Item -ItemType Directory -Path $OutDir -Force
    $format = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, 'Sixteen', 'Mono')
    $voices = @($audio.GetInstalledVoices() |
        Where-Object { $_.Enabled -and $_.VoiceInfo.Culture.TwoLetterISOLanguageName -eq 'en' } |
        Select-Object -First 2)
    if ($voices.Count -ne 2) { throw 'This cross-voice check requires two installed English Windows voices.' }
    $words = @{
        oliver = 'Oliver'
        olivia = 'Olivia'
        allover = 'all over'
        olive = 'olive'
        ollie = 'Ollie'
        deliver = 'deliver'
        activate = 'activate'
        weather = 'what is the weather like'
        hello = 'hello there'
    }
    for ($voice = 0; $voice -lt $voices.Count; $voice++) {
        $audio.SelectVoice($voices[$voice].VoiceInfo.Name)
        foreach ($word in ($words.Keys | Sort-Object)) {
            foreach ($variation in 'normal','quiet','fast','slow') {
                $audio.Rate = switch ($variation) { 'fast' { 2 }; 'slow' { -2 }; default { 0 } }
                $audio.Volume = if ($variation -eq 'quiet') { 25 } else { 100 }
                $file = Join-Path $OutDir ("$voice-$word-$variation.wav")
                $audio.SetOutputToWaveFile($file, $format)
                $audio.Speak($words[$word])
                $audio.SetOutputToNull()
            }
        }
    }
} finally { $audio.Dispose() }
