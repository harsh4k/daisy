param(
    [Parameter(Mandatory=$true)][string]$ReportDir,
    [switch]$EnforceBudget,
    [switch]$LimitResidentMemory,
    [switch]$LiveCapture,
    [string]$InputName,
    [switch]$Speak,
    [switch]$AskBrain,
    [string]$Voice
)
$ErrorActionPreference = 'Stop'
$route = ''
$endpoint = ''
if ($LiveCapture) {
    $route = 'Windows default capture input'
    if ($InputName) {
        $devices = @(Get-PnpDevice -PresentOnly -Class AudioEndpoint | Where-Object {
            $_.Status -eq 'OK' -and $_.InstanceId -like 'SWD\MMDEVAPI\{0.0.1.*' -and
            $_.FriendlyName.StartsWith($InputName, [StringComparison]::OrdinalIgnoreCase)
        })
        if ($devices.Count -ne 1) { throw "Expected one capture input with the name '$InputName'." }
        $route = $devices[0].FriendlyName
        $endpoint = $devices[0].InstanceId.Substring('SWD\MMDEVAPI\'.Length)
    }
} elseif ($InputName) { throw 'Select an input together with -LiveCapture.' }
if ($Voice -and !$Speak) { throw 'Select a voice together with -Speak.' }
$null = New-Item -ItemType Directory -Path $ReportDir -Force
$ReportDir = (Resolve-Path -LiteralPath $ReportDir).Path
$native = Split-Path -Parent $PSScriptRoot
$zig = Join-Path $env:LOCALAPPDATA 'DaisyNativeTools/zig-x86_64-windows-0.15.2/zig.exe'
$library = Join-Path $ReportDir 'oliver-command.dll'
$fixtures = Join-Path $ReportDir 'fixtures'
& (Join-Path $PSScriptRoot 'command_fixtures.ps1') -OutDir $fixtures
& $zig cc -target x86_64-windows-gnu -Os -Wall -Wextra -Werror -shared '-Wl,--export-all-symbols' `
    (Join-Path $PSScriptRoot 'wake_fingerprint.c') (Join-Path $PSScriptRoot 'command_match.c') `
    (Join-Path $PSScriptRoot 'command_stream.c') -o $library
if ($LASTEXITCODE) { throw "Command matcher build failed ($LASTEXITCODE)." }
python.exe -B (Join-Path $PSScriptRoot 'check_command_fingerprint.py') $library $fixtures $ReportDir
if ($LASTEXITCODE) { throw "Synthetic command test failed ($LASTEXITCODE)." }
python.exe -B (Join-Path $PSScriptRoot 'check_command_stream.py') $library $fixtures $ReportDir
if ($LASTEXITCODE) { throw "Streaming command test failed ($LASTEXITCODE)." }
$exe = & (Join-Path $native 'build.ps1') -OutDir $ReportDir -CommandFixture
if (Get-Process DaisyNative,DaisyNativeCommandFixture,Notepad -ErrorAction SilentlyContinue) {
    throw 'Close the native Daisy preview and Notepad before the isolated action check.'
}

$note = 'daisy-oliver-probe-' + [Guid]::NewGuid().ToString('N')
$document = Join-Path $ReportDir ($note + '.txt')
[IO.File]::WriteAllText($document, 'Daisy native voice action fixture')
$options = New-Object Diagnostics.ProcessStartInfo
$options.FileName = $exe
$options.UseShellExecute = $false
$options.CreateNoWindow = $true
$options.RedirectStandardOutput = $true
$options.EnvironmentVariables['DAISY_NATIVE_PREVIEW_WIDTH'] = '1024'
$options.EnvironmentVariables['DAISY_NATIVE_PREVIEW_FILE'] = Join-Path $ReportDir 'command-panel.bmp'
$options.EnvironmentVariables['DAISY_COMMAND_FIXTURE_DIR'] = $ReportDir
$options.EnvironmentVariables['DAISY_COMMAND_FIXTURE_NOTE'] = $note
if ($LimitResidentMemory) { $options.EnvironmentVariables['DAISY_COMMAND_LIMIT_RESIDENT'] = '1' }
else { $options.EnvironmentVariables.Remove('DAISY_COMMAND_LIMIT_RESIDENT') }
$options.EnvironmentVariables.Remove('DAISY_COMMAND_LIVE_CAPTURE')
$options.EnvironmentVariables.Remove('DAISY_COMMAND_CAPTURE_ENDPOINT')
if ($LiveCapture) {
    $options.EnvironmentVariables['DAISY_COMMAND_LIVE_CAPTURE'] = '1'
    if ($endpoint) { $options.EnvironmentVariables['DAISY_COMMAND_CAPTURE_ENDPOINT'] = $endpoint }
}
foreach ($name in 'DAISY_COMMAND_SPEAK', 'DAISY_COMMAND_VOICE', 'DAISY_COMMAND_ASK_BRAIN') {
    $options.EnvironmentVariables.Remove($name)
}
if ($Speak) { $options.EnvironmentVariables['DAISY_COMMAND_SPEAK'] = '1' }
if ($Voice) { $options.EnvironmentVariables['DAISY_COMMAND_VOICE'] = $Voice }
if ($AskBrain) { $options.EnvironmentVariables['DAISY_COMMAND_ASK_BRAIN'] = '1' }
# A cold model load alone took 13 s on this PC; the probe's own receive limit is 120 s.
$timeout = 16000 + $(if ($Speak) { 30000 } else { 0 }) + $(if ($AskBrain) { 150000 } else { 0 })

$process = [Diagnostics.Process]::Start($options)
try {
    $pending = $process.StandardOutput.ReadToEndAsync()
    if (!$process.WaitForExit($timeout)) { throw 'The native command probe did not finish.' }
    $payload = $pending.GetAwaiter().GetResult()
    if ($process.ExitCode) { throw "Native command probe returned stage $($process.ExitCode). $payload" }
    $receipt = $payload | ConvertFrom-Json
    if (!$receipt.verified) { throw 'The native probe did not verify its Notepad window.' }
    $size = (Get-Item -LiteralPath $exe).Length + (Get-Item -LiteralPath (Join-Path $ReportDir 'command-profile.bin')).Length
    $scope = 'Native panel and matcher using prerecorded PCM; opens and verifies a disposable Notepad document.'
    if ($AskBrain) { $scope += ' Then one WinHTTP chat request to the local Ollama service.' }
    if ($Speak) { $scope += ' Then SAPI speaks the confirmation in the same process.' }
    $brain = $null
    if ($AskBrain) {
        $answer = Get-Content -LiteralPath (Join-Path $ReportDir 'brain-reply.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        $brain = $receipt.brain | Add-Member -PassThru -NotePropertyMembers ([ordered]@{
            Model = $answer.model
            Reply = $answer.message.content
            OllamaLoadDurationNs = $answer.load_duration
            OllamaTotalDurationNs = $answer.total_duration
            OllamaEvalCount = $answer.eval_count
        })
    }
    $result = [ordered]@{
        Verified = $true
        Scope = $scope
        LiveMicrophone = if ($LiveCapture) { $route } else { $null }
        CapturePackets = $receipt.micPackets
        CaptureFrames = $receipt.micFrames
        NonSilentPackets = $receipt.micNonSilent
        Discontinuities = $receipt.micDiscontinuities
        LargestCaptureGapMs = $receipt.micGapMs
        PhysicalMicCandidates = $receipt.micCandidates
        PhysicalMicMatches = $receipt.micMatches
        PeakWorkingBytes = $receipt.peakWorkingBytes
        PeakPrivateCommitBytes = $receipt.peakPrivateCommitBytes
        ReadyPeakWorkingBytes = $receipt.readyPeakWorkingBytes
        FeedbackPeakWorkingBytes = $receipt.feedbackPeakWorkingBytes
        LaunchPeakWorkingBytes = $receipt.launchPeakWorkingBytes
        TurnPageFaults = $receipt.turnPageFaults
        ResidentLimitEnabled = $LimitResidentMemory.IsPresent
        RecognitionUs = $receipt.recognitionUs
        FeedbackUs = $receipt.feedbackUs
        VerifiedUs = $receipt.verifiedUs
        Brain = $brain
        Speech = if ($Speak) { $receipt.speech } else { $null }
        EnGbVoices = if ($Speak) { @($receipt.speech.voices | Where-Object { $_.enGB } | ForEach-Object { $_.name }) } else { $null }
        PrototypeAssetsBytes = $size
        MemoryCapBytes = 10000000
        InstallCapBytes = 100000000
        WithinFixtureBudget = ($receipt.peakWorkingBytes -le 10000000 -and
                               $receipt.peakPrivateCommitBytes -le 10000000 -and $size -le 100000000)
    }
    $result | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $ReportDir 'action.json') -Encoding UTF8
    $result | ConvertTo-Json -Depth 6
    if ($LiveCapture -and ($receipt.micFrames -lt 48000 -or !$receipt.micPackets -or $receipt.micDiscontinuities -or
        $receipt.micGapMs -gt 150)) { throw 'The physical microphone stream was incomplete or interrupted.' }
    if ($EnforceBudget -and !$result.WithinFixtureBudget) { throw 'The native fixture exceeded its resource limits.' }
} finally {
    if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
    $process.Dispose()
    Get-Process Notepad -ErrorAction SilentlyContinue | Where-Object {
        $_.MainWindowHandle -ne [IntPtr]::Zero -and $_.MainWindowTitle.Contains($note)
    } | ForEach-Object { $null = $_.CloseMainWindow() }
}
