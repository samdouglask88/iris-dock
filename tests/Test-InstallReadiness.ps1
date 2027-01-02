$ErrorActionPreference = 'Stop'

function Assert-Iris($Condition, [string] $Message) {
    if (-not $Condition) { throw $Message }
}

$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('iris-update-test-' + [guid]::NewGuid().ToString('N'))
$package = Join-Path $testRoot 'package'
$profileRoot = Join-Path $testRoot 'profile'
$installer = Join-Path $package 'Install-IrisDock.ps1'
$target = Join-Path (Join-Path $profileRoot 'Programs\Íris Dock') 'IrisDock.exe'
$previousLocal = $env:LOCALAPPDATA
$testState = @{ FailStartup = $false; RestartedPrevious = $false }
$localProcess = Get-Process -Id $PID
$exitedProcess = Microsoft.PowerShell.Management\Start-Process -FilePath $localProcess.Path -ArgumentList '-NoProfile','-Command','exit 7' -WindowStyle Hidden -PassThru -Wait

function Get-CimInstance { @() }
function Get-ScheduledTask { $null }
function Stop-Process { throw 'Este teste não deve encerrar processos.' }
function Start-Process {
    param($FilePath, $WorkingDirectory, [string[]] $ArgumentList, [switch] $PassThru)
    Assert-Iris ($FilePath -eq $target) 'A atualização tentou abrir um executável fora do ambiente de teste.'
    if (-not $PassThru) {
        $testState.RestartedPrevious = $true
        return
    }
    Assert-Iris ($ArgumentList[0] -eq '--startup-ready') 'A atualização abriu o processo sem pedir confirmação.'
    if ($testState.FailStartup) { return $exitedProcess }
    $event = [Threading.EventWaitHandle]::OpenExisting("Local\IrisDock.StartupReady.$($ArgumentList[1])")
    try { [void]$event.Set() } finally { $event.Dispose() }
    return $localProcess
}

try {
    [void][IO.Directory]::CreateDirectory($package)
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $target))
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '..\scripts\Install-IrisDock.ps1') -Destination $installer
    [IO.File]::WriteAllText((Join-Path $package 'IrisDock.exe'), 'compilacao-nova')
    [IO.File]::WriteAllText($target, 'compilacao-anterior')
    $env:LOCALAPPDATA = $profileRoot

    & $installer
    Assert-Iris ([IO.File]::ReadAllText($target) -eq 'compilacao-nova') 'O pacote confirmado não foi mantido.'

    [IO.File]::WriteAllText((Join-Path $package 'IrisDock.exe'), 'compilacao-com-falha')
    $testState.FailStartup = $true
    $failure = $null
    try { & $installer } catch { $failure = $_ }
    Assert-Iris ($failure.Exception.Message -like '*antes de inicializar o dock*') 'A saída prematura não foi detectada.'
    Assert-Iris ([IO.File]::ReadAllText($target) -eq 'compilacao-nova') 'A versão anterior não foi restaurada.'
    Assert-Iris $testState.RestartedPrevious 'O rollback não abriu a versão anterior.'

    $tokens = $null
    $parseErrors = $null
    $ast = [Management.Automation.Language.Parser]::ParseFile($installer, [ref]$tokens, [ref]$parseErrors)
    Assert-Iris ($parseErrors.Count -eq 0) 'O instalador contém erros de sintaxe.'
    $waitFunction = $ast.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Wait-IrisStartup' }, $false)
    . ([scriptblock]::Create($waitFunction.Extent.Text))
    $unsignaled = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::ManualReset)
    try {
        $failure = $null
        try { Wait-IrisStartup -Process $localProcess -ReadyEvent $unsignaled -TimeoutSeconds 1 } catch { $failure = $_ }
        Assert-Iris ($failure.Exception.Message -like '*não confirmou a inicialização*') 'Um processo vivo sem dock foi aceito.'
    } finally { $unsignaled.Dispose() }
    Write-Host 'OK: inicialização confirmada, saída prematura com rollback e processo sem confirmação.'
} finally {
    $env:LOCALAPPDATA = $previousLocal
    $exitedProcess.Dispose()
    $localProcess.Dispose()
    $resolvedTestRoot = [IO.Path]::GetFullPath($testRoot)
    $tempPrefix = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\iris-update-test-'
    if ($resolvedTestRoot.StartsWith($tempPrefix, [StringComparison]::OrdinalIgnoreCase) -and
        (Test-Path -LiteralPath $resolvedTestRoot)) {
        Remove-Item -LiteralPath $resolvedTestRoot -Recurse -Force
    }
}
