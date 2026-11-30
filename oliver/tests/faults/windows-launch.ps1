param([switch]$Voice)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Run this test in an unlocked Windows user session.' }
if (-not $env:OLIVER_TEST_DATABASE_URL) { throw 'Set OLIVER_TEST_DATABASE_URL to a disposable database.' }

$env:OLIVER_DATABASE_URL = $env:OLIVER_TEST_DATABASE_URL
$env:OLIVER_LOCAL_PORT = '0'
$env:OLIVER_LOCAL_WORKER_PORT = '0'
$env:OLIVER_WORKER_DATA_DIR = Join-Path $env:TEMP ('oliver-windows-smoke-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $env:OLIVER_WORKER_DATA_DIR | Out-Null
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$coordinator = Join-Path $root 'target/debug/oliver-coordinator.exe'
$worker = Join-Path $root 'target/debug/oliver-windows-worker.exe'
$hostLog = Join-Path $env:OLIVER_WORKER_DATA_DIR 'host.log'

& $coordinator migrate
if ($LASTEXITCODE -ne 0) { throw 'Migrations failed.' }
$owner = [guid]::NewGuid().ToString()
$client = & $coordinator enroll-device $owner owner_client
if ($LASTEXITCODE -ne 0) { throw 'Client enrollment failed.' }
$env:OLIVER_WORKER_TOKEN = & $coordinator enroll-device $owner windows_executor
if ($LASTEXITCODE -ne 0) { throw 'Executor enrollment failed.' }
$workerId = ($env:OLIVER_WORKER_TOKEN -split '\.')[1]
$headers = @{ Authorization = "Bearer $client" }
$hostProcess = $null
$workerProcess = $null
try {
    $hostProcess = Start-Process -FilePath $coordinator -RedirectStandardOutput $hostLog -WindowStyle Hidden -PassThru
    $deadline = [datetime]::UtcNow.AddSeconds(8)
    do {
        if ($hostProcess.HasExited) { throw 'Coordinator exited before startup.' }
        $banner = Get-Content -LiteralPath $hostLog -Raw -ErrorAction SilentlyContinue
        $ports = [regex]::Match(($banner ?? ''), 'Oliver listening on 127\.0\.0\.1:(\d+)\r?\nOliver worker listening on 127\.0\.0\.1:(\d+)')
        if (-not $ports.Success) { Start-Sleep -Milliseconds 100 }
    } until ($ports.Success -or [datetime]::UtcNow -ge $deadline)
    if (-not $ports.Success) { throw 'Coordinator did not announce its loopback listeners.' }

    $base = "http://127.0.0.1:$($ports.Groups[1].Value)"
    $env:OLIVER_LOCAL_WORKER_PORT = $ports.Groups[2].Value
    if ($Voice) {
        $marker = Join-Path $env:OLIVER_WORKER_DATA_DIR 'worker.stop'
        New-Item -ItemType File -Path $marker | Out-Null
        $workerProcess = Start-Process -FilePath $worker -WindowStyle Hidden -PassThru
        $env:OLIVER_TEST_VOICE_ORIGIN = $base
        $env:OLIVER_TEST_VOICE_CLIENT = $client
        $env:OLIVER_TEST_VOICE_EXECUTOR = $workerId
        try {
            powershell.exe -NoProfile -File (Join-Path $PSScriptRoot 'windows-voice.ps1') -UseTaskFixture
            if ($LASTEXITCODE -ne 0) { throw 'The Windows voice case failed.' }
        } finally {
            Remove-Item Env:OLIVER_TEST_VOICE_ORIGIN, Env:OLIVER_TEST_VOICE_CLIENT, Env:OLIVER_TEST_VOICE_EXECUTOR -ErrorAction SilentlyContinue
        }
        $history = Invoke-RestMethod "$base/v1/tasks" -Headers $headers -TimeoutSec 5
        if ($history.Count -ne 1) { throw 'The voice flow did not create exactly one task.' }
        $queued = $history[0]
        if ($queued.state -ne 'waiting_for_device') { throw 'Voice task advanced while the local Stop marker was present.' }
        Remove-Item -LiteralPath $marker
    } else {
        $body = @{ request_id = [guid]::NewGuid().ToString(); executor_id = $workerId; kind = 'open_notepad' } | ConvertTo-Json -Compress
        $queued = Invoke-RestMethod "$base/v1/tasks" -Method Post -Headers $headers -ContentType 'application/json' -Body $body -TimeoutSec 5
        if ($queued.state -ne 'waiting_for_device') { throw 'Task did not wait for its executor.' }
        $workerProcess = Start-Process -FilePath $worker -WindowStyle Hidden -PassThru
    }
    $deadline = [datetime]::UtcNow.AddSeconds(25)
    do {
        if ($workerProcess.HasExited) { throw 'Windows worker exited before reporting a result.' }
        $task = Invoke-RestMethod "$base/v1/tasks/$($queued.task_id)" -Headers $headers -TimeoutSec 5
        if ($task.state -in @('needs_input', 'outcome_unknown', 'failed')) { throw "Notepad could not be verified ($($task.state))." }
        if ($task.state -ne 'succeeded') { Start-Sleep -Milliseconds 200 }
    } until ($task.state -eq 'succeeded' -or [datetime]::UtcNow -ge $deadline)
    if ($task.state -ne 'succeeded' -or $task.result -notin @('opened', 'already_open')) {
        throw "Windows worker did not report a verified Notepad window ($($task.state))."
    }
    Write-Output "PASS: Windows worker and coordinator verified Notepad ($($task.result))."
} finally {
    foreach ($process in @($workerProcess, $hostProcess)) {
        if ($null -ne $process -and -not $process.HasExited) { Stop-Process -InputObject $process }
    }
    Remove-Item Env:OLIVER_WORKER_TOKEN -ErrorAction SilentlyContinue
}
