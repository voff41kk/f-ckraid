param(
    [switch]$SelfContained
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj = Join-Path $root 'src\RaidCommand.csproj'
$dist = Join-Path $root 'dist\FuckRaid'
$zip  = Join-Path $root 'dist\FuckRaid-win-x64.zip'

Get-Process -Name 'RaidCommand','FuckRaid' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source
$portableDotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet-sdk8\dotnet.exe'
if (Test-Path $portableDotnet) { $dotnet = $portableDotnet }
if (-not $dotnet) { throw "dotnet SDK not found. Run https://dot.net/v1/dotnet-install.ps1 or install .NET 8 SDK." }

Write-Host "Using dotnet: $dotnet" -ForegroundColor Cyan
$distRoot = Join-Path $root 'dist'
if (Test-Path $distRoot) {
    Get-ChildItem -Path $distRoot -Filter 'RaidCommand*' -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
}
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
if (Test-Path $zip) { Remove-Item $zip -Force }

$sc = if ($SelfContained) { 'true' } else { 'false' }
& $dotnet publish $proj -c Release -r win-x64 --self-contained $sc -o $dist
if ($LASTEXITCODE -ne 0) { throw "Publish failed ($LASTEXITCODE)" }

# Удаляем отладочные символы и XML-документацию WebView2 перед упаковкой
Get-ChildItem -Path $dist -Recurse -Include '*.xml','*.pdb' -File -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue

New-Item -ItemType Directory -Force -Path (Split-Path $zip) | Out-Null
Compress-Archive -Path "$dist\*" -DestinationPath $zip -Force
$sizeMb = [Math]::Round((Get-Item $zip).Length / 1MB, 1)
Write-Host "Готово! Архив F*CK RAID для отправки друзьям: $zip ($sizeMb МБ)" -ForegroundColor Green
