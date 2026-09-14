$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$portableSdk = Join-Path $projectRoot '..\..\work\dotnet-sdk\dotnet.exe'
$dotnet = if (Test-Path $portableSdk) { $portableSdk } else { 'dotnet' }

$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.dotnet-home'
$env:NUGET_PACKAGES = Join-Path $projectRoot '.nuget'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

& $dotnet build (Join-Path $projectRoot 'RadioTwin.csproj') -c Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "Сборка готова: bin\Release\net8.0-windows\RadioTwin.exe" -ForegroundColor Green
