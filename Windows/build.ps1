# Builds StickFlash for Windows: one self-contained StickFlash.exe (no .NET install needed on the PC)
# plus stickflash-cli.exe, into .\dist. Run on Windows with the .NET 10 SDK:
#   powershell -ExecutionPolicy Bypass -File build.ps1
# Add -Test to run the unit tests first.
param([switch]$Test)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if ($Test) { dotnet test tests\StickFlash.Core.Tests }

$out = Join-Path $PSScriptRoot 'dist'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

$common = @('-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
            '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-o', $out)
dotnet publish src\StickFlash.App @common
dotnet publish src\StickFlash.Cli @common

Get-ChildItem $out -Filter *.pdb | Remove-Item
Write-Host "Built $out\StickFlash.exe and $out\stickflash-cli.exe"
