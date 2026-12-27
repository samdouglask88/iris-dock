param([string]$Dotnet = 'dotnet')

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\Iris.Dock\Iris.Dock.csproj'
$version = [string]([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
if (-not $version) { throw 'A versão do projeto não foi definida.' }

$publishDirectory = Join-Path $root 'dist\publish'
$packageDirectory = Join-Path $root 'dist\package'
$archive = Join-Path $root "dist\IrisDock-$version-Windows-x64.zip"
& $Dotnet publish $project -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -o $publishDirectory
if ($LASTEXITCODE -ne 0) { throw 'Falha ao compilar o Íris Dock.' }

New-Item -ItemType Directory -Path $packageDirectory -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $publishDirectory 'IrisDock.exe') -Destination $packageDirectory -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Install-IrisDock.ps1') -Destination $packageDirectory -Force
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination $packageDirectory -Force
foreach ($name in @('LICENCAS.txt', 'TERMOS.txt', 'PRIVACIDADE.txt', 'NAUDIO-LICENSE.txt')) {
    Copy-Item -LiteralPath (Join-Path $root "docs\$name") -Destination $packageDirectory -Force
}
Compress-Archive -Path (Join-Path $packageDirectory '*') -DestinationPath $archive -Force
Write-Host "Pacote criado: $archive"
