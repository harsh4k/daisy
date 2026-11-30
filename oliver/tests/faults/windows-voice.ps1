param([switch]$UseTaskFixture)

$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop') {
    throw 'Run this audio test using Windows PowerShell (powershell.exe).'
}

$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Add-Type -AssemblyName System.Speech
Add-Type -AssemblyName System.Net.Http
Add-Type -AssemblyName System.Web.Extensions
$sources = (Get-ChildItem -LiteralPath (Join-Path $root 'apps/windows-voice') -Filter '*.cs' -File).FullName
Add-Type -Path $sources -ReferencedAssemblies 'System.Speech', 'System.Net.Http', 'System.Web.Extensions'

$path = Join-Path ([System.IO.Path]::GetTempPath()) ("oliver-voice-test-$([guid]::NewGuid()).wav")
$listener = [Oliver.Voice.WindowsListener]::new()
$voice = [System.Speech.Synthesis.SpeechSynthesizer]::new()
$stopping = [System.Threading.CancellationToken]::None

function Write-Wave([System.Speech.Synthesis.PromptBuilder]$Prompt) {
    $voice.SetOutputToWaveFile($path)
    try {
        $voice.Speak($Prompt)
    } finally {
        $voice.SetOutputToNull()
    }
    $listener.UseWaveFile($path)
}

$cases = @(
    @{ Phrase = 'Oliver wake up'; Accept = $true }
    @{ Phrase = 'Oliver, wake up!'; Accept = $true }
    @{ Phrase = 'Oliver'; Accept = $true }
    @{ Phrase = 'Olivia'; Accept = $false }
    @{ Phrase = 'all over'; Accept = $false }
    @{ Phrase = 'all over wake up'; Accept = $false }
    @{ Phrase = 'Olivia wake up'; Accept = $false }
    @{ Phrase = 'hello'; Accept = $false }
    @{ Phrase = 'my friend Oliver lives nearby'; Accept = $false }
    @{ Phrase = 'the game is all over now'; Accept = $false }
    @{ Phrase = 'yesterday I said Oliver wake up to my laptop'; Accept = $false }
)
$requests = @('Please open notepad', 'Play some music')

try {
    $voices = @($voice.GetInstalledVoices() | Where-Object {
        $_.Enabled -and $_.VoiceInfo.Culture.TwoLetterISOLanguageName -eq 'en'
    })
    if ($voices.Count -eq 0) { throw 'Install a Windows English text-to-speech voice to run this test.' }

    foreach ($installed in $voices) {
        $voice.SelectVoice($installed.VoiceInfo.Name)
        foreach ($case in $cases) {
            $prompt = [System.Speech.Synthesis.PromptBuilder]::new()
            $prompt.AppendText($case.Phrase)
            Write-Wave $prompt
            $woke = $listener.HeardWake($stopping)
            $listener.CloseInput()
            if ($woke -ne $case.Accept) {
                throw "Unexpected wake result ($woke) for '$($case.Phrase)' with $($installed.VoiceInfo.Name)."
            }
        }

        foreach ($phrase in $requests) {
            $prompt = [System.Speech.Synthesis.PromptBuilder]::new()
            $prompt.AppendText($phrase)
            Write-Wave $prompt
            $transcript = $listener.ReadRequest($stopping)
            $listener.CloseInput()
            if ($null -eq $transcript -or $transcript.TrimEnd('.', '!') -ne $phrase) {
                throw "Heard '$transcript' for '$phrase' with $($installed.VoiceInfo.Name)."
            }
        }
    }

    $prompt = [System.Speech.Synthesis.PromptBuilder]::new()
    $prompt.AppendBreak([TimeSpan]::FromSeconds(6))
    Write-Wave $prompt
    if ($null -ne $listener.ReadRequest($stopping)) { throw 'Silence generated a request transcript.' }
    $listener.CloseInput()

    $prompt = [System.Speech.Synthesis.PromptBuilder]::new()
    $prompt.AppendText('Oliver wake up')
    Write-Wave $prompt
    if (-not $listener.HeardWake($stopping)) { throw 'Wake detection did not resume after silence.' }
    $listener.CloseInput()

    Write-Output "PASS: $($voices.Count * $cases.Count) wake checks, $($voices.Count * $requests.Count) request transcripts, silence, and wake rearming."

    $readout = [IO.MemoryStream]::new()
    $interrupted = [IO.MemoryStream]::new()
    $cancel = [System.Threading.CancellationTokenSource]::new()
    try {
        if (-not [Oliver.Voice.VoiceReadout]::Speak('Notepad is open.', $stopping, $readout)) {
            throw 'The Windows readout did not complete.'
        }
        $samples = $readout.ToArray()
        if ($samples.Length -lt 1000 -or [Text.Encoding]::ASCII.GetString($samples, 0, 4) -ne 'RIFF' -or
            [Text.Encoding]::ASCII.GetString($samples, 8, 4) -ne 'WAVE') {
            throw 'Readout did not produce a WAV with audio samples.'
        }
        [IO.File]::WriteAllBytes($path, $samples)
        $listener.UseWaveFile($path)
        if ($listener.HeardWake($stopping)) { throw 'The result readout matched the wake phrase.' }
        $listener.CloseInput()

        $cancel.CancelAfter(50)
        try {
            $null = [Oliver.Voice.VoiceReadout]::Speak(('This is the cancellation test. ' * 300), $cancel.Token, $interrupted)
            throw 'Cancellation did not interrupt a long readout.'
        } catch {
            if ($_.Exception.InnerException -isnot [OperationCanceledException]) { throw }
        }
        Write-Output 'PASS: local readout produced playable audio and supported cancellation.'
    } finally {
        $readout.Dispose()
        $interrupted.Dispose()
        $cancel.Dispose()
    }

    if ($UseTaskFixture) {
        if (-not $env:OLIVER_TEST_VOICE_ORIGIN -or -not $env:OLIVER_TEST_VOICE_CLIENT -or -not $env:OLIVER_TEST_VOICE_EXECUTOR) {
            throw 'Use windows-launch.ps1 -Voice to start the disposable task fixture.'
        }
        $listener.CloseInput()
        $prompt = [System.Speech.Synthesis.PromptBuilder]::new()
        $prompt.AppendText('Please open notepad')
        Write-Wave $prompt
        $draft = $listener.ReadRequest($stopping)
        $listener.CloseInput()
        $tasks = [Oliver.Voice.VoiceTasks]::new($env:OLIVER_TEST_VOICE_ORIGIN, $env:OLIVER_TEST_VOICE_CLIENT, '')
        try {
            $tasks.Connect($stopping)
            $unsupported = $tasks.Handle('Do not open Notepad', [Func[string, bool]]{ throw 'Unsupported request reached review.' }, $stopping)
            if ($null -ne $unsupported) { throw 'An unsupported command produced a readout.' }
            $script:reviews = 0
            $declined = $tasks.Handle($draft, [Func[string, bool]]{
                param($review)
                if ($review -ne "Send Open Notepad to Windows executor $($env:OLIVER_TEST_VOICE_EXECUTOR)?") {
                    throw 'Review did not identify the action and executor.'
                }
                $script:reviews++
                return $false
            }, $stopping)
            $headers = @{ Authorization = "Bearer $($env:OLIVER_TEST_VOICE_CLIENT)" }
            $before = Invoke-RestMethod "$($env:OLIVER_TEST_VOICE_ORIGIN)/v1/tasks" -Headers $headers -TimeoutSec 5
            if ($script:reviews -ne 1 -or $before.Count -ne 0 -or $null -ne $declined) {
                throw 'A declined transcript created a task, skipped review, or produced a readout.'
            }
            $waiting = $tasks.Handle($draft, [Func[string, bool]]{ $true }, $stopping)
            if ($waiting -ne 'Last seen waiting for Windows. Check recent tasks for updates.') {
                throw 'Voice reported the wrong result while the worker was stopped.'
            }
        } finally {
            $tasks.Dispose()
        }
        Write-Output 'PASS: recognized speech went through review and authenticated task intake.'
    }
} finally {
    $listener.Dispose()
    $voice.Dispose()
    Remove-Item -LiteralPath $path -ErrorAction SilentlyContinue
}
