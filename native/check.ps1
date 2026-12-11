param(
    [string]$Zig = (Join-Path $env:LOCALAPPDATA 'DaisyNativeTools/zig-x86_64-windows-0.15.2/zig.exe'),
    [string]$ReportDir = (Join-Path $PSScriptRoot '../dist/native-evidence'),
    [switch]$Headless
)
$ErrorActionPreference = 'Stop'
$app = & (Join-Path $PSScriptRoot 'build.ps1') -Zig $Zig | Select-Object -Last 1
New-Item -ItemType Directory -Path $ReportDir -Force | Out-Null
$mediaCheck = & (Join-Path $PSScriptRoot 'build.ps1') -Zig $Zig -OutDir $ReportDir -CheckMedia
$receiver = Start-Process -FilePath $mediaCheck -WindowStyle Hidden -Wait -PassThru
try {
    if ($receiver.ExitCode) { throw "The media action check failed ($($receiver.ExitCode))." }
    Write-Output 'PASS playback input and scoped YouTube, Spotify and Liked Songs launch arguments.'
} finally { $receiver.Dispose() }
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies 'System.Drawing' -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

public static class DaisyNativeCheck
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    public struct MemoryCounters
    {
        public uint Size, PageFaultCount;
        public UIntPtr PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool, PeakNonPagedPool, NonPagedPool;
        public UIntPtr Commit, PeakCommit, PrivateBytes;
    }
    [DllImport("kernel32")]
    public static extern bool K32GetProcessMemoryInfo(IntPtr process, out MemoryCounters counters, uint size);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(string name, string title);
    [DllImport("user32")]
    public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32")]
    public static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32")]
    public static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32")]
    public static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr w, IntPtr l,
        uint flags, uint timeout, out IntPtr result);
    [DllImport("user32")]
    public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32")]
    public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32")]
    public static extern IntPtr GetForegroundWindow();
    public static IntPtr Send(IntPtr hwnd, uint msg, IntPtr w, IntPtr l)
    {
        IntPtr result;
        if (SendMessageTimeout(hwnd, msg, w, l, 2, 2000, out result) == IntPtr.Zero)
            throw new InvalidOperationException("Native window did not respond to message " + msg);
        return result;
    }
    public static void Capture(IntPtr hwnd, string source, string path)
    {
        if (Send(hwnd, 0x8001, IntPtr.Zero, IntPtr.Zero) == IntPtr.Zero)
            throw new InvalidOperationException("Could not capture the native island.");
        using (var bitmap = new Bitmap(source))
            bitmap.Save(path, ImageFormat.Png);
    }
}
'@

if ([DaisyNativeCheck]::SetThreadDpiAwarenessContext([IntPtr](-4)) -eq [IntPtr]::Zero) {
    throw 'The measurement thread could not enable physical-pixel coordinates.'
}
function Bounds([IntPtr]$hwnd) {
    $rect = New-Object DaisyNativeCheck+Rect
    if (![DaisyNativeCheck]::GetWindowRect($hwnd, [ref]$rect)) { throw 'Could not read island bounds.' }
    $rect
}
function Signal([IntPtr]$hwnd, [uint32]$message, [IntPtr]$location = [IntPtr]::Zero) {
    $null = [DaisyNativeCheck]::Send($hwnd, $message, [IntPtr]::Zero, $location)
}
function Click([IntPtr]$hwnd, [double]$x, [double]$y, [int]$dpi) {
    $location = [IntPtr](([int][math]::Round($y * $dpi / 96) -shl 16) -bor
                        [int][math]::Round($x * $dpi / 96))
    Signal $hwnd 0x0202 $location
}
function PreviewMedia([IntPtr]$hwnd) {
    [DaisyNativeCheck]::Send($hwnd, 0x8002, [IntPtr]::Zero, [IntPtr]::Zero).ToInt32()
}
function CheckMediaButtons([IntPtr]$hwnd, [double]$width, [int]$dpi) {
    $positions = 64, ($width / 2), ($width - 64)
    $commands = 0xB1, 0xB3, 0xB0
    for ($index = 0; $index -lt $commands.Count; $index++) {
        Click $hwnd $positions[$index] 103 $dpi
        $deadline = [Diagnostics.Stopwatch]::StartNew()
        do {
            $actual = PreviewMedia $hwnd
            if ($actual) { break }
            Start-Sleep -Milliseconds 15
        } while ($deadline.Elapsed.TotalSeconds -lt 1)
        if ($actual -ne $commands[$index]) { throw "Playback control $index delivered command $actual." }
    }
}
function CheckStageSize([IntPtr]$hwnd, $expected) {
    $actual = Bounds $hwnd
    if ($actual.Left -ne $expected.Left -or $actual.Right -ne $expected.Right -or
        $actual.Top -ne $expected.Top -or $actual.Bottom -ne $expected.Bottom) {
        throw 'Page navigation moved the expanded island.'
    }
}
function ImageHash([string]$path) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { [Convert]::ToBase64String($sha.ComputeHash([IO.File]::ReadAllBytes($path))) }
    finally { $sha.Dispose() }
}
function PreviewWindow($process) {
    $deadline = [Diagnostics.Stopwatch]::StartNew()
    $ownerId = [uint32]0
    do {
        $handle = [DaisyNativeCheck]::FindWindow('DaisyNativeIsland', 'Daisy Native')
        if ($handle -ne [IntPtr]::Zero) {
            $null = [DaisyNativeCheck]::GetWindowThreadProcessId($handle, [ref]$ownerId)
            if ($ownerId -ne $process.Id) { throw 'Another Daisy Native preview is already running.' }
            if ([DaisyNativeCheck]::GetDpiForWindow($handle) -gt 0) { return $handle }
        }
        Start-Sleep -Milliseconds 50
    } while ($deadline.Elapsed.TotalSeconds -lt 4 -and !$process.HasExited)
    throw 'Could not find the native pill.'
}
function ClosePreview($process, [IntPtr]$hwnd) {
    if ($hwnd -ne [IntPtr]::Zero -and !$process.HasExited) {
        try { Signal $hwnd 0x0010 } catch { }
    }
    if (!$process.WaitForExit(1500)) { $process.Kill() }
    $process.Dispose()
}
function MeasurePreview($process, [string]$state) {
    $process.Refresh()
    $children = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($process.Id)")
    if ($children.Count) { throw 'Preview has unaccounted child processes.' }
    $memory = New-Object DaisyNativeCheck+MemoryCounters
    $size = [uint32][Runtime.InteropServices.Marshal]::SizeOf($memory)
    if (![DaisyNativeCheck]::K32GetProcessMemoryInfo($process.Handle, [ref]$memory, $size)) {
        throw 'Windows did not return process memory counters.'
    }
    [pscustomobject]@{
        State = $state
        PrivateBytes = $memory.PrivateBytes.ToUInt64()
        PeakCommitBytes = $memory.PeakCommit.ToUInt64()
        WorkingBytes = $memory.WorkingSet.ToUInt64()
        PeakWorkingBytes = $memory.PeakWorkingSet.ToUInt64()
    }
}
function StartFixture([int]$width, [string]$bitmap) {
    $options = New-Object Diagnostics.ProcessStartInfo
    $options.FileName = $app
    $options.UseShellExecute = $false
    $options.CreateNoWindow = $true
    $options.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $options.EnvironmentVariables['DAISY_NATIVE_PREVIEW_WIDTH'] = [string]$width
    $options.EnvironmentVariables['DAISY_NATIVE_PREVIEW_FILE'] = $bitmap
    [Diagnostics.Process]::Start($options)
}

$cases = foreach ($width in 390, 768, 1440) {
    $bitmap = Join-Path (Resolve-Path -LiteralPath $ReportDir).Path 'native.bmp'
    $process = StartFixture $width $bitmap
    $hwnd = [IntPtr]::Zero
    try {
        $hwnd = PreviewWindow $process
        if ([DaisyNativeCheck]::IsWindowVisible($hwnd)) { throw 'The rendering fixture became visible.' }

        $dpi = [DaisyNativeCheck]::GetDpiForWindow($hwnd)
        $compact = Bounds $hwnd
        [DaisyNativeCheck]::Capture($hwnd, $bitmap, (Join-Path $ReportDir "$width-compact.png"))
        Signal $hwnd 0x02A1
        $expanded = Bounds $hwnd
        if ($expanded.Bottom - $expanded.Top -le $compact.Bottom - $compact.Top) {
            throw 'Hover did not expand the native pill.'
        }
        $limit = [math]::Round($width * $dpi / 96, [MidpointRounding]::AwayFromZero) - 2 * [math]::Round(8 * $dpi / 96)
        $actualWidth = $expanded.Right - $expanded.Left
        if ($actualWidth -gt $limit) {
            throw "Expanded panel is $actualWidth pixels, above the $limit limit at $width logical pixels ($dpi DPI)."
        }
        if ([math]::Abs($compact.Left + $compact.Right - $expanded.Left - $expanded.Right) -gt 1 -or
            $compact.Top -ne $expanded.Top) { throw "Island anchor moved on hover at $width." }
        [DaisyNativeCheck]::Capture($hwnd, $bitmap, (Join-Path $ReportDir "$width-expanded.png"))
        $panelWidth = ($expanded.Right - $expanded.Left) * 96.0 / $dpi
        CheckMediaButtons $hwnd $panelWidth $dpi
        Click $hwnd 45 147 $dpi
        Start-Sleep -Milliseconds 1100
        [DaisyNativeCheck]::Capture($hwnd, $bitmap, (Join-Path $ReportDir "$width-focusing.png"))
        if ((ImageHash (Join-Path $ReportDir "$width-expanded.png")) -eq
            (ImageHash (Join-Path $ReportDir "$width-focusing.png"))) {
            throw 'Focus timer did not change its readout.'
        }
        Click $hwnd 86 181 $dpi
        CheckStageSize $hwnd $expanded
        Click $hwnd ($panelWidth / 2) 103 $dpi
        if (PreviewMedia $hwnd) { throw 'Calendar triggered playback.' }
        $calendar = Join-Path $ReportDir "$width-calendar.png"
        $previous = Join-Path $ReportDir "$width-calendar-previous.png"
        $restored = Join-Path $ReportDir "$width-calendar-restored.png"
        [DaisyNativeCheck]::Capture($hwnd, $bitmap, $calendar)
        Click $hwnd 34 68 $dpi
        [DaisyNativeCheck]::Capture($hwnd, $bitmap, $previous)
        if ((ImageHash $calendar) -eq (ImageHash $previous)) { throw 'Previous month did not change the calendar.' }
        Click $hwnd ($panelWidth - 34) 68 $dpi
        [DaisyNativeCheck]::Capture($hwnd, $bitmap, $restored)
        if ((ImageHash $calendar) -ne (ImageHash $restored)) { throw 'Next month did not restore the calendar.' }
        Click $hwnd 34 68 $dpi
        Click $hwnd ($panelWidth - 42) 24 $dpi
        [DaisyNativeCheck]::Capture($hwnd, $bitmap, $restored)
        if ((ImageHash $calendar) -ne (ImageHash $restored)) { throw 'Today did not restore the calendar.' }
        Click $hwnd 45 24 $dpi
        Click $hwnd ($panelWidth - 86) 181 $dpi
        CheckStageSize $hwnd $expanded
        $system = Join-Path $ReportDir "$width-system.png"
        $sampling = Join-Path $ReportDir "$width-system-sampling.png"
        [DaisyNativeCheck]::Capture($hwnd, $bitmap, $sampling)
        Start-Sleep -Milliseconds 1700
        [DaisyNativeCheck]::Capture($hwnd, $bitmap, $system)
        if ((ImageHash $sampling) -eq (ImageHash $system)) { throw 'System counters did not update.' }
        for ($index = 0; $index -lt 20; $index++) {
            Signal $hwnd 0x02A3
            $actual = Bounds $hwnd
            if ($actual.Left -ne $compact.Left -or $actual.Right -ne $compact.Right) {
                throw "Pill drifted after hover cycle $index at $width."
            }
            Signal $hwnd 0x02A1
        }
        MeasurePreview $process "Playback, Calendar and System at $width logical pixels"
    } finally { ClosePreview $process $hwnd }
}

if (!$Headless) {
    $process = Start-Process -FilePath $app -WindowStyle Hidden -PassThru
    $hwnd = [IntPtr]::Zero
    try {
        $hwnd = PreviewWindow $process
        Start-Sleep -Milliseconds 300
        if (![DaisyNativeCheck]::IsWindowVisible($hwnd)) {
            throw 'The normal pill is hidden. Switch away from fullscreen apps or run with -Headless.'
        }
        if ([DaisyNativeCheck]::GetForegroundWindow() -eq $hwnd) { throw 'Pill stole window focus.' }
        Signal $hwnd 0x02A1
        $dpi = [DaisyNativeCheck]::GetDpiForWindow($hwnd)
        $expanded = Bounds $hwnd
        $panelWidth = ($expanded.Right - $expanded.Left) * 96.0 / $dpi
        Click $hwnd 86 181 $dpi
        CheckStageSize $hwnd $expanded
        Click $hwnd 45 24 $dpi
        Click $hwnd ($panelWidth - 86) 181 $dpi
        Start-Sleep -Milliseconds 1200
        $cases += MeasurePreview $process 'Visible System view after Calendar'
    } finally { ClosePreview $process $hwnd }
}

$report = [pscustomobject]@{
    ExecutableBytes = (Get-Item -LiteralPath $app).Length
    RuntimeCapBytes = 10000000
    Cases = @($cases)
}
$report | ConvertTo-Json -Depth 4 | Tee-Object -FilePath (Join-Path $ReportDir 'measurements.json')
if ($cases | Where-Object {
    $_.PeakCommitBytes -ge $report.RuntimeCapBytes -or $_.PeakWorkingBytes -ge $report.RuntimeCapBytes
}) {
    throw 'Native preview exceeded its 10 MB runtime cap.'
}
Write-Output 'PASS native playback, hover, timer, calendar, system counters and memory gate.'
