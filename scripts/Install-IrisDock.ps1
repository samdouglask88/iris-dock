param()

$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot 'IrisDock.exe'
if (-not (Test-Path -LiteralPath $source)) {
    throw 'IrisDock.exe não foi encontrado ao lado do instalador.'
}

$installDirectory = Join-Path $env:LOCALAPPDATA 'Programs\Íris Dock'
$target = Join-Path $installDirectory 'IrisDock.exe'
New-Item -ItemType Directory -Path $installDirectory -Force | Out-Null
$stage = Join-Path $installDirectory ('IrisDock-stage-' + [guid]::NewGuid().ToString('N') + '.exe')
$backup = Join-Path $installDirectory ('IrisDock-previous-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.exe')
Copy-Item -LiteralPath $source -Destination $stage
$expectedHash = (Get-FileHash -LiteralPath $stage).Hash

$taskName = 'IrisDock Auto Restart'
$task = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
$restoreTask = $task -and $task.State -ne 'Disabled'
if ($restoreTask) { Disable-ScheduledTask -TaskName $taskName | Out-Null }

$replaced = $false
try {
    $processes = @(Get-CimInstance Win32_Process -Filter "Name = 'IrisDock.exe'" |
        Where-Object { $_.ExecutablePath -eq $target })
    foreach ($process in ($processes | Where-Object { $_.CommandLine -notmatch '--taskbar-watchdog' })) {
        Stop-Process -Id $process.ProcessId -Force -ErrorAction SilentlyContinue
    }
    foreach ($process in $processes) {
        $running = Get-Process -Id $process.ProcessId -ErrorAction SilentlyContinue
        if ($running) { $null = $running.WaitForExit(8000) }
    }

    if (Test-Path -LiteralPath $target) {
        [IO.File]::Replace($stage, $target, $backup)
        $replaced = $true
    } else {
        [IO.File]::Move($stage, $target)
    }
    if ((Get-FileHash -LiteralPath $target).Hash -ne $expectedHash) {
        throw 'O executável instalado difere do pacote.'
    }

    Start-Process -FilePath $target -WorkingDirectory $installDirectory
    Start-Sleep -Seconds 4
    $main = @(Get-CimInstance Win32_Process -Filter "Name = 'IrisDock.exe'" |
        Where-Object { $_.ExecutablePath -eq $target -and $_.CommandLine -notmatch '--taskbar-watchdog' })
    if ($main.Count -ne 1) { throw 'O Íris Dock não iniciou após a instalação.' }

    Write-Host "Íris Dock $((Get-Item -LiteralPath $target).VersionInfo.ProductVersion) instalado e aberto."
    if ($replaced) { Write-Host "Cópia da versão anterior: $backup" }
} catch {
    if ($replaced -and (Test-Path -LiteralPath $backup)) {
        $failed = Join-Path $installDirectory ('IrisDock-failed-' + [guid]::NewGuid().ToString('N') + '.exe')
        [IO.File]::Replace($backup, $target, $failed)
        Start-Process -FilePath $target -WorkingDirectory $installDirectory
    }
    throw
} finally {
    if ($restoreTask) { Enable-ScheduledTask -TaskName $taskName | Out-Null }
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage }
}
