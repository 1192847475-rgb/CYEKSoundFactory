$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
& "$PSScriptRoot\Prepare.ps1"
if ($LASTEXITCODE) { throw 'Restore failed' }
dotnet publish .\CYEKSoundFactory.csproj -c Release --no-restore -o .\dist
if ($LASTEXITCODE) { throw 'Publish failed' }
if (!(Test-Path .\dist\libsndfile_x64.dll)) { throw 'Missing libsndfile' }
Write-Host "Ready: $PSScriptRoot\dist\CYEKSoundFactory.exe"
