param(
    [switch]$SelfContained,
    [switch]$NoKill
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj = Join-Path $root 'src\RaidCommand.csproj'
$distRoot = Join-Path $root 'dist'
$dist = Join-Path $distRoot 'RaidHub'
$zip  = Join-Path $distRoot 'FuckRaid-win-x64.zip'

$running = Get-Process -Name 'RaidCommand','FuckRaid' -ErrorAction SilentlyContinue
if ($running -and -not $NoKill) {
    $running | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 300
    $running = Get-Process -Name 'RaidCommand','FuckRaid' -ErrorAction SilentlyContinue
}

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source
$portableDotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet-sdk8\dotnet.exe'
if (Test-Path $portableDotnet) { $dotnet = $portableDotnet }
if (-not $dotnet) { throw "dotnet SDK not found. Run https://dot.net/v1/dotnet-install.ps1 or install .NET 8 SDK." }

Write-Host "Using dotnet: $dotnet" -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $distRoot | Out-Null

# Убираем устаревшие папки прошлых сборок (RaidCommand*, FuckRaid, stage_*)
Get-ChildItem -Path $distRoot -Directory -ErrorAction SilentlyContinue | Where-Object {
    $_.Name -like 'RaidCommand*' -or $_.Name -eq 'FuckRaid' -or $_.Name -like 'stage_*'
} | ForEach-Object {
    try {
        Remove-Item -Path $_.FullName -Recurse -Force -ErrorAction Stop
    } catch {
        Write-Warning "Не удалось удалить $($_.Name) (возможно, занята процессом): $($_.Exception.Message)"
    }
}

$sc = if ($SelfContained) { 'true' } else { 'false' }
$useTempStage = $false
if ($running -and $NoKill) {
    $useTempStage = $true
    $outDir = Join-Path $env:TEMP ("RaidHub_stage_" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
    Write-Warning "FuckRaid.exe запущен (PID=$($running.Id -join ',')) — собираю архив через %TEMP%, папка dist\RaidHub не перезаписана."
} else {
    $outDir = $dist
    if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
}

try {
    & $dotnet publish $proj -c Release -r win-x64 --self-contained $sc -o $outDir
    if ($LASTEXITCODE -ne 0) { throw "Publish failed ($LASTEXITCODE)" }

    # Удаляем отладочные символы и XML-документацию WebView2 перед упаковкой
    Get-ChildItem -Path $outDir -Recurse -Include '*.xml','*.pdb' -File -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue

    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path "$outDir\*" -DestinationPath $zip -CompressionLevel Optimal -Force
    $sizeMb = [Math]::Round((Get-Item $zip).Length / 1MB, 2)
    Write-Host "Готово! RaidHub собран в: $outDir" -ForegroundColor Green
    Write-Host "Архив для друзей и автообновления: $zip ($sizeMb МБ)" -ForegroundColor Green
} finally {
    if ($useTempStage -and (Test-Path $outDir)) {
        Remove-Item -Path $outDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
