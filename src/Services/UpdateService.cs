using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RaidCommand.Services;

public sealed record UpdateCheckResult(
    bool Ok,
    bool HasUpdate,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseUrl,
    string DownloadUrl,
    string AssetName,
    long AssetSize,
    string Sha256,
    string Notes,
    string? Error);

public static class UpdateService
{
    private static readonly Regex RepoRegex = new(
        @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$",
        RegexOptions.Compiled);

    private static readonly HashSet<string> AllowedDownloadHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "github.com",
        "api.github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com"
    };

    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = true })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private static readonly HttpClient DownloadHttp = new(new HttpClientHandler { AllowAutoRedirect = true })
    {
        Timeout = TimeSpan.FromMinutes(5)
    };

    static UpdateService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd($"FuckRaid/{SettingsService.AppVersion}");
        Http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        DownloadHttp.DefaultRequestHeaders.UserAgent.ParseAdd($"FuckRaid/{SettingsService.AppVersion}");
    }

    public static async Task<UpdateCheckResult> CheckAsync(string? repo)
    {
        var current = SettingsService.AppVersion;
        var cleanRepo = (repo ?? "").Trim().Trim('/');
        if (cleanRepo.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
            cleanRepo = cleanRepo["https://github.com/".Length..].TrimEnd('/');
        if (cleanRepo.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            cleanRepo = cleanRepo[..^4];

        if (string.IsNullOrEmpty(cleanRepo))
        {
            return new UpdateCheckResult(
                Ok: true,
                HasUpdate: false,
                CurrentVersion: current,
                LatestVersion: current,
                ReleaseUrl: "",
                DownloadUrl: "",
                AssetName: "",
                AssetSize: 0,
                Sha256: "",
                Notes: "",
                Error: "Укажите репозиторий GitHub в настройках (owner/repo)");
        }

        if (!RepoRegex.IsMatch(cleanRepo))
        {
            return new UpdateCheckResult(
                Ok: false,
                HasUpdate: false,
                CurrentVersion: current,
                LatestVersion: "",
                ReleaseUrl: "",
                DownloadUrl: "",
                AssetName: "",
                AssetSize: 0,
                Sha256: "",
                Notes: "",
                Error: "Неверный формат репозитория. Используйте owner/repo");
        }

        try
        {
            var url = $"https://api.github.com/repos/{cleanRepo}/releases/latest";
            using var resp = await Http.GetAsync(url);
            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    Ok: false,
                    HasUpdate: false,
                    CurrentVersion: current,
                    LatestVersion: "",
                    ReleaseUrl: "",
                    DownloadUrl: "",
                    AssetName: "",
                    AssetSize: 0,
                    Sha256: "",
                    Notes: "",
                    Error: $"GitHub вернул HTTP {(int)resp.StatusCode}");
            }

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var tag = root.TryGetProperty("tag_name", out var tagEl) ? (tagEl.GetString() ?? "") : "";
            var htmlUrl = root.TryGetProperty("html_url", out var urlEl) ? (urlEl.GetString() ?? "") : "";
            var body = root.TryGetProperty("body", out var bodyEl) ? (bodyEl.GetString() ?? "") : "";

            string dlUrl = "", assetName = "", sha256 = "";
            long assetSize = 0;

            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                JsonElement? bestAsset = null;
                foreach (var a in assetsEl.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                    if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.Contains("RaidHub", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("FuckRaid", StringComparison.OrdinalIgnoreCase))
                    {
                        bestAsset = a;
                        break;
                    }
                    bestAsset ??= a;
                }

                if (bestAsset.HasValue)
                {
                    var a = bestAsset.Value;
                    assetName = a.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                    dlUrl = a.TryGetProperty("browser_download_url", out var dEl) ? (dEl.GetString() ?? "") : "";
                    assetSize = a.TryGetProperty("size", out var sEl) && sEl.TryGetInt64(out var sv) ? sv : 0;
                    if (a.TryGetProperty("digest", out var digEl))
                    {
                        var dig = digEl.GetString() ?? "";
                        if (dig.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                            sha256 = dig["sha256:".Length..].Trim();
                    }
                }
            }

            if (!string.IsNullOrEmpty(dlUrl) && !IsAllowedDownloadUrl(dlUrl))
                dlUrl = "";

            var hasUpdate = IsNewerSemver(tag, current);
            return new UpdateCheckResult(
                Ok: true,
                HasUpdate: hasUpdate,
                CurrentVersion: current,
                LatestVersion: string.IsNullOrEmpty(tag) ? current : tag.TrimStart('v', 'V'),
                ReleaseUrl: htmlUrl,
                DownloadUrl: dlUrl,
                AssetName: assetName,
                AssetSize: assetSize,
                Sha256: sha256,
                Notes: body.Length > 1200 ? body[..1200] + "…" : body,
                Error: null);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(
                Ok: false,
                HasUpdate: false,
                CurrentVersion: current,
                LatestVersion: "",
                ReleaseUrl: "",
                DownloadUrl: "",
                AssetName: "",
                AssetSize: 0,
                Sha256: "",
                Notes: "",
                Error: $"Не удалось проверить обновления: {ex.Message}");
        }
    }

    public static bool IsAllowedDownloadUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        return uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
               && AllowedDownloadHosts.Contains(uri.Host);
    }

    private static int _installingFlag;

    public static async Task<(bool Ok, string? Error)> DownloadAndLaunchInstallerAsync(
        string downloadUrl,
        string? expectedSha256,
        Action<int, string> onProgress,
        CancellationToken ct = default)
    {
        if (Interlocked.CompareExchange(ref _installingFlag, 1, 0) != 0)
            return (false, "Обновление уже загружается");
        var normalizedSha = (expectedSha256 ?? "").Trim();
        if (!Regex.IsMatch(normalizedSha, "^[0-9a-fA-F]{64}$"))
        {
            Interlocked.Exchange(ref _installingFlag, 0);
            return (false, "Отсутствует контрольная сумма SHA-256 для релиза — автообновление отклонено");
        }
        if (!IsAllowedDownloadUrl(downloadUrl))
        {
            Interlocked.Exchange(ref _installingFlag, 0);
            return (false, "Неразрешённый адрес загрузки (ожидается https://github.com/...)");
        }

        var targetDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var currentExe = Path.Combine(targetDir, "FuckRaid.exe");
        if (!File.Exists(currentExe) || Path.GetPathRoot(targetDir)!.TrimEnd('\\').Equals(targetDir, StringComparison.OrdinalIgnoreCase))
        {
            Interlocked.Exchange(ref _installingFlag, 0);
            return (false, "Автообновление доступно только для установленной/распакованной папки FuckRaid.exe");
        }

        var id = Guid.NewGuid().ToString("N")[..10];
        var tempZip = Path.Combine(Path.GetTempPath(), $"FuckRaid-upd-{id}.zip");
        var tempExtract = Path.Combine(Path.GetTempPath(), $"FuckRaid-upd-{id}");
        var helperPs1 = Path.Combine(Path.GetTempPath(), $"fuckraid-apply-{id}.ps1");

        var started = false;
        try
        {
            onProgress(2, "Подключение к GitHub...");
            using var resp = await DownloadHttp.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
                return (false, $"Не удалось скачать архив (HTTP {(int)resp.StatusCode})");

            if (resp.RequestMessage?.RequestUri != null && !IsAllowedDownloadUrl(resp.RequestMessage.RequestUri.AbsoluteUri))
                return (false, "Перенаправление на неразрешённый домен отклонено");

            var totalBytes = resp.Content.Headers.ContentLength ?? -1;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = File.Create(tempZip))
            {
                var buf = new byte[65536];
                long readTotal = 0;
                int lastPct = 2;
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    readTotal += n;
                    if (totalBytes > 0)
                    {
                        int pct = Math.Clamp((int)(readTotal * 80 / totalBytes), 2, 82);
                        if (pct >= lastPct + 3 || pct == 82)
                        {
                            lastPct = pct;
                            var mb = readTotal / 1048576.0;
                            var totMb = totalBytes / 1048576.0;
                            onProgress(pct, $"Скачивание обновления... {mb:0.0} / {totMb:0.0} МБ");
                        }
                    }
                }
            }

            onProgress(85, "Проверка контрольной суммы SHA-256...");
            await using (var fs = File.OpenRead(tempZip))
            {
                var hashBytes = await SHA256.HashDataAsync(fs, ct);
                var actualHex = Convert.ToHexString(hashBytes);
                if (!actualHex.Equals(normalizedSha, StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteFile(tempZip);
                    return (false, "Контрольная сумма SHA-256 не совпала — загрузка отклонена");
                }
            }

            onProgress(90, "Распаковка архива...");
            if (Directory.Exists(tempExtract)) Directory.Delete(tempExtract, recursive: true);
            ZipFile.ExtractToDirectory(tempZip, tempExtract, overwriteFiles: true);

            var payloadDir = tempExtract;
            if (!File.Exists(Path.Combine(payloadDir, "FuckRaid.exe")))
            {
                var sub = Directory.GetDirectories(tempExtract)
                    .FirstOrDefault(d => File.Exists(Path.Combine(d, "FuckRaid.exe")));
                if (sub == null)
                {
                    TryDeleteFile(tempZip);
                    TryDeleteDir(tempExtract);
                    return (false, "В архиве не найден FuckRaid.exe");
                }
                payloadDir = sub;
            }

            onProgress(96, "Подготовка перезапуска...");
            var pid = Environment.ProcessId;
            // Helper script waits for current exe to exit, replaces ONLY program folder (never %APPDATA%\RaidCommand\), and relaunches.
            var script = BuildHelperScript(pid, payloadDir, tempExtract, tempZip, targetDir, currentExe);
            await File.WriteAllTextAsync(helperPs1, script, new UTF8Encoding(true), ct);

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{helperPs1}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            Process.Start(psi);
            started = true;

            onProgress(100, "Перезапуск RaidHub...");
            return (true, null);
        }
        catch (Exception ex)
        {
            TryDeleteFile(tempZip);
            TryDeleteDir(tempExtract);
            TryDeleteFile(helperPs1);
            return (false, $"Ошибка обновления: {ex.Message}");
        }
        finally
        {
            if (!started)
                Interlocked.Exchange(ref _installingFlag, 0);
        }
    }

    private static string BuildHelperScript(int pid, string payloadDir, string tempRoot, string tempZip, string targetDir, string exePath)
    {
        static string Esc(string s) => s.Replace("'", "''");
        return $@"$ErrorActionPreference = 'SilentlyContinue'
$pidToWait = {pid}
$payload = '{Esc(payloadDir)}'
$tempRoot = '{Esc(tempRoot)}'
$tempZip = '{Esc(tempZip)}'
$target = '{Esc(targetDir)}'
$exe = '{Esc(exePath)}'

for ($i = 0; $i -lt 40; $i++) {{
    if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) {{ break }}
    Start-Sleep -Milliseconds 300
}}
Start-Sleep -Milliseconds 400

if (Test-Path $payload) {{
    Copy-Item -Path (Join-Path $payload '*') -Destination $target -Recurse -Force
}}

Start-Process -FilePath $exe -WorkingDirectory $target

Start-Sleep -Seconds 2
if (Test-Path $tempZip) {{ Remove-Item $tempZip -Force }}
if (Test-Path $tempRoot) {{ Remove-Item $tempRoot -Recurse -Force }}
Remove-Item $MyInvocation.MyCommand.Path -Force
";
    }

    private static void TryDeleteFile(string p)
    {
        try { if (File.Exists(p)) File.Delete(p); } catch { }
    }

    private static void TryDeleteDir(string p)
    {
        try { if (Directory.Exists(p)) Directory.Delete(p, recursive: true); } catch { }
    }

    private static bool IsNewerSemver(string? candidateRaw, string currentRaw)
    {
        if (!TryParseSemver(candidateRaw, out var cMaj, out var cMin, out var cPat))
            return false;
        if (!TryParseSemver(currentRaw, out var curMaj, out var curMin, out var curPat))
            return false;

        if (cMaj != curMaj) return cMaj > curMaj;
        if (cMin != curMin) return cMin > curMin;
        return cPat > curPat;
    }

    private static bool TryParseSemver(string? raw, out int maj, out int min, out int pat)
    {
        maj = min = pat = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var clean = raw.Trim().TrimStart('v', 'V');
        var dash = clean.IndexOfAny(new[] { '-', '+' });
        if (dash >= 0) clean = clean[..dash];
        var parts = clean.Split('.');
        if (parts.Length < 2) return false;
        if (!int.TryParse(parts[0], out maj)) return false;
        if (!int.TryParse(parts[1], out min)) return false;
        if (parts.Length >= 3) int.TryParse(parts[2], out pat);
        return true;
    }
}
