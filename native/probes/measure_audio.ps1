param(
    [ValidateSet('x86_64','x86')][string]$Arch = 'x86_64',
    [ValidateSet('off','endpoint','interface','raw')][string[]]$Routes = @('off','endpoint','interface','raw'),
    [ValidateRange(5, 45)][int]$CaptureSeconds = 5,
    [switch]$SuppressText,
    [switch]$LimitResidentMemory,
    [switch]$ExercisePanel,
    [switch]$WakeWorkload,
    [switch]$Wake
)
$ErrorActionPreference = 'Stop'
if ($WakeWorkload -and ($Wake -or $Routes.Count -ne 1 -or $Routes[0] -notin 'endpoint','raw')) {
    throw 'Use -WakeWorkload with one capture route, endpoint or raw.'
}
if ($ExercisePanel) {
    if ($Wake -or $Routes.Count -ne 1 -or $Routes[0] -notin 'endpoint','raw') {
        throw 'Use -ExercisePanel with one capture route, endpoint or raw.'
    }
    . (Join-Path $PSScriptRoot 'exercise_panel.ps1')
}
$zig = Join-Path $env:LOCALAPPDATA 'DaisyNativeTools/zig-x86_64-windows-0.15.2/zig.exe'
$headers = Join-Path (Split-Path -Parent $zig) 'lib/libc/include'
$native = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$outputDir = Join-Path $native ('../dist/native-audio-probe/' + [Guid]::NewGuid().ToString('N'))
$outputDir = (New-Item -ItemType Directory -Path $outputDir -Force).FullName
$main = Get-Content -LiteralPath (Join-Path $native 'main.c') -Raw
$declaration = @'
DWORD WINAPI probe_audio(void *unused);
static int run_island(void) {
'@
$start = @'
    if (!IsWindowVisible(window)) return 15;
    UpdateWindow(window);
    HANDLE probe = CreateThread(NULL, 0, probe_audio, NULL, 0, NULL);
    if (!probe) return 14;
    CloseHandle(probe);
    MSG message;
'@
$main = $main.Replace('static int run_island(void) {', $declaration).Replace('    MSG message;', $start)
if ($LimitResidentMemory) {
    $limit = @'
    SIZE_T minimum, maximum;
    DWORD flags;
    if (!SetProcessWorkingSetSizeEx(GetCurrentProcess(), 1024 * 1024, 9830400, QUOTA_LIMITS_HARDWS_MAX_ENABLE) ||
        !GetProcessWorkingSetSizeEx(GetCurrentProcess(), &minimum, &maximum, &flags) ||
        maximum > 9830400 || !(flags & QUOTA_LIMITS_HARDWS_MAX_ENABLE)) ExitProcess(16);
    ExitProcess((UINT)run_island());
'@
    $main = $main.Replace('    ExitProcess((UINT)run_island());', $limit)
}
$probeMain = Join-Path $outputDir 'main.c'
[IO.File]::WriteAllText($probeMain, $main)
$exe = Join-Path $outputDir "DaisyNativeAudioBench-$Arch.exe"
$sources = @('layout.c', 'paint.c', 'preview.c', 'calendar.c', 'system_glance.c', 'shortcuts.c',
    'media_commands.c','music_navigation.c') | ForEach-Object { Join-Path $native $_ }
if ($SuppressText) {
    $withoutText = (Get-Content -LiteralPath (Join-Path $native 'paint.c') -Raw) -replace '(?s)(?<=int weight\) \{).*?(?=\r?\n\})',
        ([Environment]::NewLine + '    (void)dc; (void)box; (void)value; (void)size; (void)dpi; (void)color; (void)align; (void)weight;')
    $fixturePaint = Join-Path $outputDir 'paint_without_labels.c'
    [IO.File]::WriteAllText($fixturePaint, $withoutText)
    $sources = @($sources | Where-Object { $_ -notlike '*\paint.c' }) + $fixturePaint
}
$flags = @('cc', '-target', "$Arch-windows-gnu", '-DUNICODE', '-D_UNICODE', '-std=c17', '-Os', '-s',
    '-Wall', '-Wextra', '-Werror', '-nostdlib', '-isystem', (Join-Path $headers "$Arch-windows-gnu"),
    '-isystem', (Join-Path $headers 'any-windows-any'), '-Wl,--subsystem,windows', '-I', $native)
$entry = if ($Arch -eq 'x86') { '-Wl,-e,daisy_entry@0' } else { '-Wl,-e,daisy_entry' }
$probe = if ($Wake) { 'sapi_wake.c' } else { 'event_audio.c' }
if ($WakeWorkload) {
    $flags += '-DDAISY_WAKE_WORKLOAD'
    $sources += (Join-Path $PSScriptRoot 'wake_fingerprint.c'), (Join-Path $PSScriptRoot 'wake_workload.c')
    $wakeWorkloadDir = Join-Path $outputDir 'workload'
    & (Join-Path $PSScriptRoot 'wake_fixtures.ps1') -OutDir $wakeWorkloadDir
}
& $zig @flags $entry $probeMain (Join-Path $PSScriptRoot $probe) @sources -lkernel32 -luser32 -lgdi32 -limm32 -ladvapi32 -lole32 -o $exe
if ($LASTEXITCODE) { throw "Compilation failed ($LASTEXITCODE)." }
$cases = $Routes | ForEach-Object { @{ Id = $_; Env = 'DAISY_AUDIO_PROBE_ROUTE'; Value = $_ } }
if ($Wake) {
    Add-Type -AssemblyName System.Speech
    $fixtures = Join-Path $outputDir 'synthetic'
    New-Item -ItemType Directory -Path $fixtures -Force | Out-Null
    $audio = New-Object System.Speech.Synthesis.SpeechSynthesizer
    try {
        $format = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, 'Sixteen', 'Mono')
        $voices = @($audio.GetInstalledVoices() |
            Where-Object { $_.Enabled -and $_.VoiceInfo.Culture.TwoLetterISOLanguageName -eq 'en' } |
            Select-Object -First 2)
        if (!$voices.Count) { throw 'The wake probe needs an installed English Windows text-to-speech voice.' }
        $cases = for ($index = 0; $index -lt $voices.Count; $index++) {
            $name = $voices[$index].VoiceInfo.Name
            Write-Host "Voice $($index + 1) uses $name."
            $audio.SelectVoice($name)
            foreach ($fixture in @(
                @{ Id = 'wake'; Words = 'Oliver'; Volume = 100; Expected = 1 },
                @{ Id = 'quiet'; Words = 'Oliver'; Volume = 25; Expected = 1 },
                @{ Id = 'negative'; Words = 'Olivia'; Volume = 100; Expected = 0 },
                @{ Id = 'near'; Words = 'all over'; Volume = 100; Expected = 0 }
            )) {
                $id = "voice-$($index + 1)-$($fixture.Id)"
                $file = Join-Path $fixtures "$id.wav"
                $audio.Volume = $fixture.Volume
                $audio.SetOutputToWaveFile($file, $format)
                $audio.Speak($fixture.Words)
                $audio.SetOutputToNull()
                @{ Id = $id; Env = 'DAISY_WAKE_PROBE_FILE'; Value = $file; Expected = $fixture.Expected }
            }
        }
    } finally { $audio.Dispose() }
}
$report = foreach ($case in $cases) {
    $mode = $case.Id
    $result = Join-Path $outputDir "$mode.txt"
    $options = New-Object Diagnostics.ProcessStartInfo
    $options.FileName = $exe
    $options.CreateNoWindow = $true
    $options.UseShellExecute = $false
    $options.RedirectStandardOutput = $true
    $options.EnvironmentVariables[$case.Env] = $case.Value
    $options.EnvironmentVariables['DAISY_AUDIO_PROBE_SECONDS'] = [string]$CaptureSeconds
    if ($WakeWorkload) { $options.EnvironmentVariables['DAISY_WAKE_FIXTURE_DIR'] = $wakeWorkloadDir }
    $process = [Diagnostics.Process]::Start($options)
    try {
        $output = $process.StandardOutput.ReadToEndAsync()
        $panel = $null
        if ($ExercisePanel) {
            $activity = [ProbePanel]::Run($process.Id, $CaptureSeconds)
            $panel = [pscustomobject]@{Cycles = $activity[0]; SlowestMessageMs = $activity[1]}
        }
        if (!$process.WaitForExit(($CaptureSeconds + 6) * 1000)) {
            $process.Kill()
            throw "The probe exceeded its deadline ($mode)."
        }
        $lines = $output.GetAwaiter().GetResult()
        [IO.File]::WriteAllText($result, $lines)
        if ($LimitResidentMemory -and $process.ExitCode -eq 16) {
            throw 'Windows did not apply the requested resident-memory limit.'
        }
        $final = [regex]::Match($lines, '(?m)^(?:visible|capture|processed fixture) status=(\d+) peakWorking=(\d+) peakCommit=(\d+) (?:packets=(\d+)|wake=(\d+))\b')
        if (!$final.Success) { throw "Missing measurements for $mode (exit $($process.ExitCode)). Close any running native preview before measuring. See $result." }
        $working = [long]$final.Groups[2].Value
        $commit = [long]$final.Groups[3].Value
        $recognized = $null
        $packets = $null
        $expected = $null
        $faults = $null
        $discontinuities = $null
        $largestGap = $null
        $evaluations = $null
        if ($WakeWorkload) {
            $load = [regex]::Match($lines, '(?m)^detector evaluations=(\d+) checksum=(\d+)')
            if (!$load.Success -or [int]$load.Groups[1].Value -eq 0 -or [int]$load.Groups[2].Value -eq 0) {
                throw 'The wake workload did not complete its evaluations.'
            }
            $evaluations = [int]$load.Groups[1].Value
        }
        $stream = [regex]::Match($lines, '(?m)^stream faults=(\d+) discontinuities=(\d+) largestGapMs=(\d+)')
        if ($stream.Success) {
            $faults = [int]$stream.Groups[1].Value
            $discontinuities = [int]$stream.Groups[2].Value
            $largestGap = [int]$stream.Groups[3].Value
        }
        if ($Wake) {
            $recognized = [int]$final.Groups[5].Value -eq 1
            $expected = $recognized -eq [bool]$case.Expected
        } else {
            $packets = [int]$final.Groups[4].Value
        }
        [pscustomobject]@{
            Case = $mode
            Status = ('0x{0:X8}' -f [uint32]$final.Groups[1].Value)
            ExitCode = $process.ExitCode
            Packets = $packets
            WakeDetected = $recognized
            MatchExpected = $expected
            PeakWorkingBytes = $working
            PeakPrivateCommitBytes = $commit
            StreamPageFaults = $faults
            Discontinuities = $discontinuities
            LargestPacketGapMs = $largestGap
            DetectorEvaluations = $evaluations
            ResidentLimitEnabled = [bool]$LimitResidentMemory
            PanelExercise = $panel
            MeetsMemoryCap = $working -lt 10000000 -and $commit -lt 10000000
        }
    } finally {
        if (!$process.HasExited) { $process.Kill() }
        $process.Dispose()
    }
}
$report | ConvertTo-Json | Tee-Object -FilePath (Join-Path $outputDir 'measurements.json')
