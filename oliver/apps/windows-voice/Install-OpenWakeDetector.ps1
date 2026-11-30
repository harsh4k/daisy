$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$cache = Join-Path $root '.expo'
$python = Join-Path $cache 'voice-env/Scripts/python.exe'
if (!(Test-Path -LiteralPath $python -PathType Leaf)) {
    throw 'Set up the local Oliver speech environment first. See VOICE.md.'
}
$model = 'sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01'
$archive = Join-Path $cache "$model.tar.bz2"
$url = "https://github.com/k2-fsa/sherpa-onnx/releases/download/kws-models/$model.tar.bz2"
$expected = 'F170013B4716E41B62B9BFD809687C207CEF798EF9BC6534D524E17AF9B6561A'
function Confirm-Archive([string]$path) {
    $sha = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::OpenRead($path)
    try {
        $actual = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '')
        if ($actual -ne $expected) { throw 'Keyword model checksum mismatch.' }
    } finally {
        $stream.Dispose()
        $sha.Dispose()
    }
}
if (!(Test-Path -LiteralPath $archive -PathType Leaf)) {
    $download = "$archive.part"
    & curl.exe --fail --location --silent --show-error --output $download $url
    if ($LASTEXITCODE -ne 0) { throw 'Could not download the upstream keyword model.' }
    Confirm-Archive $download
    Move-Item -LiteralPath $download -Destination $archive
}
Confirm-Archive $archive
$suffix = 'epoch-12-avg-2-chunk-16-left-64.int8.onnx'
& tar.exe -xf $archive -C $cache "$model/encoder-$suffix" "$model/decoder-$suffix" "$model/joiner-$suffix" "$model/tokens.txt"
if ($LASTEXITCODE -ne 0) { throw 'Could not extract the keyword model.' }
& $python -m pip install 'sherpa-onnx==1.13.8'
if ($LASTEXITCODE -ne 0) { throw 'Could not install the sherpa-onnx Windows wheel.' }
Write-Output 'Oliver keyword detector installed. Reload the Windows voice helper to use it.'
