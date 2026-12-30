param(
    [string]$Version = "",
    [string]$Title = "",
    [string]$Notes = "",
    [switch]$Publish
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj = Join-Path $root 'src\RaidCommand.csproj'

# Ensure portable Git & gh are visible even in older terminals
$gitBin = "$env:LOCALAPPDATA\Programs\MinGit\cmd"
$ghBin  = "$env:LOCALAPPDATA\Programs\gh\bin"
if ((Test-Path $gitBin) -and ($env:PATH -notlike "*$gitBin*")) { $env:PATH = "$gitBin;$env:PATH" }
if ((Test-Path $ghBin)  -and ($env:PATH -notlike "*$ghBin*"))  { $env:PATH = "$ghBin;$env:PATH" }

if ($Version) {
    $clean = $Version.Trim().TrimStart('v', 'V')
    $prevVer = ([xml](Get-Content $proj -Raw -Encoding UTF8)).Project.PropertyGroup.Version | Select-Object -First 1
    $csprojText = Get-Content $proj -Raw -Encoding UTF8
    $csprojText = $csprojText -replace '<Version>[^<]+</Version>', "<Version>$clean</Version>"
    Set-Content -Path $proj -Value $csprojText -Encoding UTF8 -NoNewline

    $settingsPath = Join-Path $root 'src\Services\SettingsService.cs'
    $settingsText = Get-Content $settingsPath -Raw -Encoding UTF8
    $settingsText = $settingsText -replace 'public const string AppVersion = "[^"]+";', "public const string AppVersion = `"$clean`";"
    Set-Content -Path $settingsPath -Value $settingsText -Encoding UTF8 -NoNewline

    $statePath = Join-Path $root 'src\ui\js\state.js'
    $stateText = Get-Content $statePath -Raw -Encoding UTF8
    $stateText = $stateText -replace 'RaidHub v[0-9]+\.[0-9]+\.[0-9]+', "RaidHub v$clean"
    $stateText = $stateText -replace "appVersion: '[^']+',", "appVersion: '$clean',"
    Set-Content -Path $statePath -Value $stateText -Encoding UTF8 -NoNewline

    $indexPath = Join-Path $root 'src\ui\index.html'
    $indexText = Get-Content $indexPath -Raw -Encoding UTF8
    $indexText = $indexText -replace 'id="classic-brand-ver">v[^<]+</span>', "id=`"classic-brand-ver`">v$clean</span>"
    if ($prevVer) {
        $indexText = $indexText -replace 'id="upd-modal-sub">v[^<]+</div>', "id=`"upd-modal-sub`">v$prevVer → v$clean</div>"
    }
    Set-Content -Path $indexPath -Value $indexText -Encoding UTF8 -NoNewline
    Write-Host "Версия обновлена до $clean (4 файла)" -ForegroundColor Cyan
}

powershell -ExecutionPolicy Bypass -File (Join-Path $root 'Build-Portable.ps1')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$zip = Join-Path $root 'dist\FuckRaid-win-x64.zip'
$ver = if ($Version) { $Version.Trim().TrimStart('v', 'V') } else {
    ([xml](Get-Content $proj -Raw -Encoding UTF8)).Project.PropertyGroup.Version | Select-Object -First 1
}
$sha = (Get-FileHash $zip -Algorithm SHA256).Hash
Write-Host ""
Write-Host "=== СБОРКА ГОТОВА ===" -ForegroundColor Green
Write-Host "Тег релиза: v$ver"
Write-Host "Файл:       $zip"
Write-Host "SHA-256:    $sha"

if ($Publish) {
    $ErrorActionPreference = 'Continue'
    Push-Location $root
    try {
        $relTitle = if ($Title) { $Title } else { "RaidHub v$ver" }
        $relNotes = if ($Notes) { $Notes } else { "Обновление RaidHub v$ver.`n`nSHA-256: ``$sha``" }

        Write-Host "Заливаю исходники в GitHub main..." -ForegroundColor Cyan
        git add -A
        $staged = git diff --cached --name-only
        if ($staged) {
            git commit -m "$relTitle"
            if ($LASTEXITCODE -ne 0) { throw "git commit failed" }
            git push origin main
            if ($LASTEXITCODE -ne 0) { throw "git push failed" }
        } else {
            Write-Host "Изменений в исходниках для коммита нет." -ForegroundColor Yellow
        }

        Write-Host "Публикую релиз v$ver через gh..." -ForegroundColor Cyan
        gh release create "v$ver" "$zip" --repo voff41kk/f-ckraid --title "$relTitle" --notes "$relNotes" --latest
        if ($LASTEXITCODE -ne 0) { throw "gh release create failed" }

        Write-Host "Проверяю API /releases/latest..." -ForegroundColor Cyan
        $latest = Invoke-RestMethod -Uri "https://api.github.com/repos/voff41kk/f-ckraid/releases/latest" -Headers @{ "User-Agent" = "RaidHub/$ver" }
        Write-Host ("ГОТОВО! Latest = " + $latest.tag_name + " | " + $latest.html_url) -ForegroundColor Green
    } finally {
        Pop-Location
    }
}
