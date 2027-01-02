param()

$ErrorActionPreference = 'Stop'

function Wait-IrisStartup {
    param(
        [Parameter(Mandatory)] [Diagnostics.Process] $Process,
        [Parameter(Mandatory)] [Threading.EventWaitHandle] $ReadyEvent,
        [Parameter(Mandatory)] [int] $TimeoutSeconds
    )

    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        if ($Process.HasExited) { throw "O Íris encerrou antes de inicializar o dock (código $($Process.ExitCode))." }
        if ($ReadyEvent.WaitOne(100)) {
            if ($Process.HasExited) { throw 'O Íris encerrou durante a inicialização.' }
            return
        }
    }
    throw "O Íris não confirmou a inicialização do dock em $TimeoutSeconds segundos."
}

$source = Join-Path $PSScriptRoot 'IrisDock.exe'
if (-not (Test-Path -LiteralPath $source)) {
    throw 'IrisDock.exe não foi encontrado ao lado do instalador.'
}

$installDirectory = Join-Path $env:LOCALAPPDATA 'Programs\Íris Dock'
$target = Join-Path $installDirectory 'IrisDock.exe'
New-Item -ItemType Directory -Path $installDirectory -Force | Out-Null
$stage = Join-Path $installDirectory ('IrisDock-stage-' + [guid]::NewGuid().ToString('N') + '.exe')
$backup = Join-Path $installDirectory ('IrisDock-previous-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fffffff') + '.exe')
Copy-Item -LiteralPath $source -Destination $stage
$expectedHash = (Get-FileHash -LiteralPath $stage).Hash

$taskName = 'IrisDock Auto Restart'
$task = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
$restoreTask = $task -and $task.State -ne 'Disabled'
if ($restoreTask) { Disable-ScheduledTask -TaskName $taskName | Out-Null }

$replaced = $false
$launched = $null
$readyEvent = $null
try {
    $processes = @(Get-CimInstance Win32_Process -Filter "Name = 'IrisDock.exe'" |
        Where-Object { $_.ExecutablePath -eq $target })
    foreach ($process in ($processes | Where-Object { $_.CommandLine -notmatch '--taskbar-watchdog' })) {
        $mainProcess = Get-Process -Id $process.ProcessId -ErrorAction SilentlyContinue
        if ($mainProcess -and (-not $mainProcess.CloseMainWindow() -or -not $mainProcess.WaitForExit(3500))) {
            Stop-Process -Id $process.ProcessId -Force -ErrorAction SilentlyContinue
        }
    }
    foreach ($process in $processes) {
        $running = Get-Process -Id $process.ProcessId -ErrorAction SilentlyContinue
        if ($running -and -not $running.WaitForExit(8000)) { throw 'O processo anterior ainda está em execução.' }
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

    $readyToken = [guid]::NewGuid().ToString('N')
    $readyEvent = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::ManualReset,
        "Local\IrisDock.StartupReady.$readyToken")
    $timeout = if ($replaced) { 30 } else { 120 }
    Write-Host 'Aguardando o dock iniciar. Se os termos aparecerem, revise-os para continuar.'
    $launched = Start-Process -FilePath $target -WorkingDirectory $installDirectory -ArgumentList '--startup-ready', $readyToken -PassThru
    Wait-IrisStartup -Process $launched -ReadyEvent $readyEvent -TimeoutSeconds $timeout

    if ($task) {
        $action = New-ScheduledTaskAction -Execute $target -Argument '--ensure-running'
        Set-ScheduledTask -TaskName $taskName -Action $action | Out-Null
    }
    Write-Host "Íris Dock $((Get-Item -LiteralPath $target).VersionInfo.ProductVersion) instalado e aberto."
    if ($replaced) { Write-Host "Cópia da versão anterior: $backup" }
} catch {
    if ($replaced -and (Test-Path -LiteralPath $backup)) {
        if ($launched) {
            if (-not $launched.HasExited) {
                Stop-Process -Id $launched.Id -Force
                if (-not $launched.WaitForExit(4000)) { throw 'A nova versão ainda está em execução.' }
            }
            $watchdogPattern = '--taskbar-watchdog\s+' + $launched.Id + '\s'
            $watchdogs = @(Get-CimInstance Win32_Process -Filter "Name = 'IrisDock.exe'" |
                Where-Object { $_.ExecutablePath -eq $target -and $_.CommandLine -match $watchdogPattern })
            foreach ($watchdog in $watchdogs) {
                $running = Get-Process -Id $watchdog.ProcessId -ErrorAction SilentlyContinue
                if ($running -and -not $running.WaitForExit(8000)) {
                    throw "O auxiliar ainda está restaurando a barra do Windows. Cópia da versão anterior: $backup"
                }
            }
        }
        $failed = Join-Path $installDirectory ('IrisDock-failed-' + [guid]::NewGuid().ToString('N') + '.exe')
        [IO.File]::Replace($backup, $target, $failed)
        Start-Process -FilePath $target -WorkingDirectory $installDirectory
    }
    throw
} finally {
    if ($null -ne $readyEvent) { $readyEvent.Dispose() }
    if ($restoreTask) { Enable-ScheduledTask -TaskName $taskName | Out-Null }
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage }
}
