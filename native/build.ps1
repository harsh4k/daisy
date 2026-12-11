param(
    [string]$Zig = (Join-Path $env:LOCALAPPDATA 'DaisyNativeTools/zig-x86_64-windows-0.15.2/zig.exe'),
    [string]$OutDir = (Join-Path $PSScriptRoot '../dist/native'),
    [switch]$CheckMedia,
    [switch]$CommandFixture
)
$ErrorActionPreference = 'Stop'
$compiler = Get-Command $Zig -ErrorAction Stop
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
$appName = 'DaisyNative.exe'
$inputs = 'main.c', 'layout.c', 'paint.c', 'preview.c', 'calendar.c', 'system_glance.c', 'shortcuts.c'
if ($CheckMedia) {
    $appName = 'DaisyMediaCheck.exe'
    $inputs = 'media_check.c'
}
$out = Join-Path $OutDir $appName
$sources = @($inputs) + @('media_commands.c', 'music_navigation.c') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$headers = Join-Path (Split-Path -Parent $compiler.Source) 'lib/libc/include'
$flags = @('cc', '-target', 'x86_64-windows-gnu', '-DUNICODE', '-D_UNICODE',
    '-std=c17', '-Os', '-s', '-Wall', '-Wextra', '-Werror', '-nostdlib',
    '-isystem', (Join-Path $headers 'x86_64-windows-gnu'), '-isystem', (Join-Path $headers 'any-windows-any'),
    '-Wl,--subsystem,windows', '-Wl,-e,daisy_entry')
$libraries = @('-lkernel32', '-luser32', '-lgdi32', '-limm32', '-ladvapi32')
if ($CommandFixture) {
    if ($CheckMedia) { throw 'Build the media and command fixtures separately.' }
    $out = Join-Path $OutDir 'DaisyNativeCommandFixture.exe'
    $flags += '-DDAISY_COMMAND_FIXTURE', '-I', $PSScriptRoot
    $sources += @('command_action_probe.c', 'command_match.c', 'wake_fingerprint.c',
        'command_stream.c', 'command_mic.c', 'speech_out_probe.c', 'brain_post_probe.c') | ForEach-Object {
        Join-Path $PSScriptRoot "probes/$_"
    }
    $libraries += '-lole32'
}
& $compiler.Source @flags @sources @libraries -o $out
if ($LASTEXITCODE) { throw "Native build failed ($LASTEXITCODE)." }
if ((Get-Item -LiteralPath $out).Length -ge 100000000) { throw 'Native installer payload exceeds 100 MB.' }
(Resolve-Path -LiteralPath $out).Path
