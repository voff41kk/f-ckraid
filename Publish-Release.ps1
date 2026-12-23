param(
    [string]$Version = ""
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj = Join-Path $root 'src\RaidCommand.csproj'

if ($Version) {
    $clean = $Version.Trim().TrimStart('v', 'V')
    $csprojText = Get-Content $proj -Raw -Encoding UTF8
    $csprojText = $csprojText -replace '<Version>[^<]+</Version>', "<Version>$clean</Version>"
    Set-Content -Path $proj -Value $csprojText -Encoding UTF8 -NoNewline

    $settingsPath = Join-Path $root 'src\Services\SettingsService.cs'
    $settingsText = Get-Content $settingsPath -Raw -Encoding UTF8
    $settingsText = $settingsText -replace 'public const string AppVersion = "[^"]+";', "public const string AppVersion = `"$clean`";"
    Set-Content -Path $settingsPath -Value $settingsText -Encoding UTF8 -NoNewline
    Write-Host "Версия обновлена до $clean" -ForegroundColor Cyan
}

powershell -ExecutionPolicy Bypass -File (Join-Path $root 'Build-Portable.ps1')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$zip = Join-Path $root 'dist\FuckRaid-win-x64.zip'
$ver = if ($Version) { $Version.Trim().TrimStart('v', 'V') } else {
    ([xml](Get-Content $proj -Raw -Encoding UTF8)).Project.PropertyGroup.Version | Select-Object -First 1
}
$sha = (Get-FileHash $zip -Algorithm SHA256).Hash
Write-Host ""
Write-Host "=== ГОТОВО К ПУБЛИКАЦИИ НА GITHUB RELEASES ===" -ForegroundColor Green
Write-Host "Тег релиза: v$ver"
Write-Host "Файл:       $zip"
Write-Host "SHA-256:    $sha"
Write-Host ""
Write-Host "1. Открой свой репозиторий на GitHub -> Releases -> Draft a new release."
Write-Host "2. Введи Tag: v$ver, название и описание изменений."
Write-Host "3. Перетащи FuckRaid-win-x64.zip в поле Attach binaries и нажми Publish release."
Write-Host "   У друзей при запуске F*CK RAID сверху сам всплывёт баннер и кнопка обновления!"
