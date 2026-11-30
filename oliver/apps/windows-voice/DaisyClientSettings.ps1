$daisyClientFile = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Oliver\daisy-client.xml'

function Get-DaisyClientSettings {
    if (!(Test-Path -LiteralPath $daisyClientFile -PathType Leaf)) {
        return @{ Origin = ''; Token = ''; Executor = '' }
    }
    try {
        if ((Get-Item -LiteralPath $daisyClientFile).Length -gt 16384) { throw 'Settings file too large.' }
        $connection = Import-Clixml -LiteralPath $daisyClientFile
        if ($connection.Version -ne 1 -or $connection.Credential -isnot [System.Security.SecureString]) {
            throw 'Unsupported settings file.'
        }
        try {
            $token = [System.Net.NetworkCredential]::new('', $connection.Credential).Password
            if (!$token) { throw 'Missing credential.' }
            return @{ Origin = [string]$connection.Origin; Token = $token; Executor = [string]$connection.Executor }
        } finally {
            $connection.Credential.Dispose()
        }
    } catch {
        throw 'Could not read Daisy connection settings. Run Oliver voice with -ConfigureDaisy again.'
    }
}

function Set-DaisyClientSettings([string]$Origin, [string]$Executor) {
    if ([Console]::IsInputRedirected) { throw 'Run Daisy setup in an interactive Windows terminal.' }
    $credential = Read-Host 'Paste the Oliver owner-client credential' -AsSecureString
    $temporary = "$daisyClientFile.$([Guid]::NewGuid().ToString('N')).tmp"
    try {
        $token = [System.Net.NetworkCredential]::new('', $credential).Password
        if (!$token) { throw 'An owner-client credential is required.' }
        [Oliver.Voice.DesktopVoice]::ValidateConnection($Origin, $token, $Executor)
        $directory = Split-Path -Parent $daisyClientFile
        New-Item -Path $directory -ItemType Directory -Force | Out-Null
        [pscustomobject]@{ Version = 1; Origin = $Origin; Executor = $Executor; Credential = $credential } |
            Export-Clixml -LiteralPath $temporary
        if (Test-Path -LiteralPath $daisyClientFile) {
            [IO.File]::Replace($temporary, $daisyClientFile, $null)
        } else {
            [IO.File]::Move($temporary, $daisyClientFile)
        }
        Write-Output 'Daisy connection saved for this Windows user.'
    } finally {
        if ($null -ne $credential) { $credential.Dispose() }
        if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary }
    }
}
