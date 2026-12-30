using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;

namespace RaidCommand.Services;

public sealed record WikiImageResult(string Key, string ImageUrl, string PageUrl, string Title, string Source);

public sealed class WikiImageService
{
    private const string RuApi = "https://escapefromtarkov.fandom.com/ru/api.php";
    private const string EnApi = "https://escapefromtarkov.fandom.com/api.php";
    private const string CacheUrlPrefix = "https://raidcmd-cache.local/wiki_imgs/";
    private static readonly TimeSpan NoneEntryTtl = TimeSpan.FromHours(1);

    private static readonly HttpClient ApiHttp = new() { Timeout = TimeSpan.FromSeconds(12) };
    private static readonly HttpClient ImgHttp = new() { Timeout = TimeSpan.FromSeconds(18) };

    private static readonly HashSet<string> AllowedCustomExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".gif"
    };

    private static readonly JsonSerializerOptions CacheJsonOpts = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    private sealed class WikiCacheEntry
    {
        public string Key { get; set; } = "";
        public string ImageUrl { get; set; } = "";
        public string PageUrl { get; set; } = "";
        public string Title { get; set; } = "";
        public string Source { get; set; } = "";
        public DateTime? CachedAtUtc { get; set; }

        public WikiImageResult ToResult(string overrideKey) =>
            new(overrideKey, ImageUrl ?? "", PageUrl ?? "", Title ?? "", Source ?? "none");
    }

    private readonly string _cachePath;
    private readonly string _imgDir;
    private readonly Dictionary<string, WikiCacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, ExtractRef>> _extractMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    private sealed class ExtractRef
    {
        public string En { get; set; } = "";
        public string Img { get; set; } = "";
        public string File { get; set; } = "";
        public string Local { get; set; } = "";
    }

    private static readonly string[] BadFileWords =
    {
        // Weapon mods & gear garbage
        "flash-hider", "flash_hider", "ar-15", "ar_15", "mount", "scope", "barrel",
        "suppressor", "silencer", "muzzle", "handguard", "pistol-grip", "pistol_grip",
        "buttstock", "magazine", "adapter", "rail", "choke", "brake", "compensator",
        "sight", "optic", "receiver", "gas-block", "gas_block", "bipod", "charger",
        // Non-location / UI assets
        "figurine", "portrait", "icon", "quest-item", "quest_item", "questitem",
        "key", "barter", "banner", "logo", "ammo", "box4x", "box5x", "box6x",
        "roubles", "interactive", "overlay", "chart", "patch", "version",
        "0.1", "0.5", "0.8", "spawn", "loot", "poster", "event", "snowman",
        "zombie", "santa", "figur", "location"
    };

    // Match standalone "map" filename/prefix without rejecting extract angles like "(Northwest_Corner_of_map)"
    private static readonly Regex BadStandaloneMapRegex = new(
        @"(?<![a-z0-9])map(?![a-z0-9])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Dictionary<string, string> BossRuToEn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["решала"] = "Reshala",
        ["килла"] = "Killa",
        ["тагилла"] = "Tagilla",
        ["глухарь"] = "Glukhar",
        ["штурман"] = "Shturman",
        ["санитар"] = "Sanitar",
        ["кабан"] = "Kaban",
        ["зрячий"] = "Zryachiy",
        ["коллонтай"] = "Kollontay",
        ["партизан"] = "Partisan",
    };

    static WikiImageService()
    {
        ApiHttp.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
        ImgHttp.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
        ImgHttp.DefaultRequestHeaders.Referrer = new Uri("https://escapefromtarkov.fandom.com/");
        ImgHttp.DefaultRequestHeaders.Accept.ParseAdd("image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
    }

    public WikiImageService(string appDataDir, string cacheDir)
    {
        _cachePath = Path.Combine(appDataDir, "wiki_cache_v2.json");
        _imgDir = Path.Combine(cacheDir, "wiki_imgs");
        Directory.CreateDirectory(_imgDir);
        LoadExtractIndex();
        LoadCache();
    }

    private void LoadExtractIndex()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "ui", "data", "wiki-extracts.json");
            if (!File.Exists(path)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            foreach (var mp in doc.RootElement.EnumerateObject())
            {
                var inner = new Dictionary<string, ExtractRef>(StringComparer.OrdinalIgnoreCase);
                foreach (var ex in mp.Value.EnumerateObject())
                {
                    inner[ex.Name] = new ExtractRef
                    {
                        En = ex.Value.TryGetProperty("en", out var e) ? (e.GetString() ?? "") : "",
                        Img = ex.Value.TryGetProperty("img", out var i) ? (i.GetString() ?? "") : "",
                        File = ex.Value.TryGetProperty("file", out var f) ? (f.GetString() ?? "") : "",
                        Local = ex.Value.TryGetProperty("local", out var l) ? (l.GetString() ?? "") : ""
                    };
                }
                _extractMap[mp.Name] = inner;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"LoadExtractIndex failed: {ex.Message}");
        }
    }

    private string? ResolveLocalCacheFile(string? imageUrl)
    {
        if (string.IsNullOrEmpty(imageUrl) || !imageUrl.StartsWith(CacheUrlPrefix, StringComparison.OrdinalIgnoreCase))
            return null;
        var name = imageUrl[CacheUrlPrefix.Length..];
        var qIdx = name.IndexOf('?');
        if (qIdx >= 0) name = name[..qIdx];
        name = Path.GetFileName(name);
        if (string.IsNullOrEmpty(name)) return null;
        return Path.Combine(_imgDir, name);
    }

    private static bool IsBadFileName(string? nameOrUrl, string kind)
    {
        if (string.IsNullOrWhiteSpace(nameOrUrl)) return false;
        var low = nameOrUrl.ToLowerInvariant();
        if (kind == "quest")
        {
            string[] badQuestWords = { "icon", "logo", "avatar", "portrait", "trader", "roubles", "badge", "spinner", "placeholder", "wordmark" };
            return badQuestWords.Any(bad => low.Contains(bad));
        }
        if (BadFileWords.Any(bad => low.Contains(bad))) return true;

        if (BadStandaloneMapRegex.IsMatch(low))
        {
            // Keep valid screenshots like "(Northwest_Corner_of_map)" or "view_of_map" for extracts
            bool isCornerAngle = kind == "extract" && (low.Contains("of_map") || low.Contains("of map"));
            if (!isCornerAngle) return true;
        }
        return false;
    }

    private static bool IsKnownBadCachedExtract(string cacheKey, WikiCacheEntry entry)
    {
        if (!cacheKey.StartsWith("extract:", StringComparison.OrdinalIgnoreCase)) return false;
        if (string.Equals(entry.Source, "custom", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(entry.Source, "bundled", StringComparison.OrdinalIgnoreCase)) return false;

        var combined = $"{entry.Title} {entry.PageUrl}".ToLowerInvariant();
        if (IsBadFileName(combined, "extract")) return true;

        // Known bad Customs fallback hits
        if (cacheKey.StartsWith("extract:customs:", StringComparison.OrdinalIgnoreCase) &&
            (combined.Contains("saferoom.png") || combined.Contains("emercom_kpp.webp") || combined.Contains("emercom kpp.webp")))
            return true;

        return false;
    }

    private static bool IsAllowedFandomUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return true;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        return uri.Scheme == "https" &&
               (uri.Host.Equals("fandom.com", StringComparison.OrdinalIgnoreCase) ||
                uri.Host.EndsWith(".fandom.com", StringComparison.OrdinalIgnoreCase));
    }

    private void LoadCache()
    {
        bool dirty = false;
        try
        {
            if (!File.Exists(_cachePath)) return;
            var list = JsonSerializer.Deserialize<Dictionary<string, WikiCacheEntry>>(File.ReadAllText(_cachePath));
            if (list == null) return;

            foreach (var kv in list)
            {
                var entry = kv.Value;
                if (entry == null) { dirty = true; continue; }

                // Drop poisoned extract entries on startup
                if (IsKnownBadCachedExtract(kv.Key, entry))
                {
                    dirty = true;
                    continue;
                }

                // Enforce 1-hour TTL for "none" entries (missing CachedAtUtc counts as expired)
                if (string.Equals(entry.Source, "none", StringComparison.OrdinalIgnoreCase))
                {
                    if (!entry.CachedAtUtc.HasValue || (DateTime.UtcNow - entry.CachedAtUtc.Value) > NoneEntryTtl)
                    {
                        dirty = true;
                        continue;
                    }
                    _cache[kv.Key] = entry;
                    continue;
                }

                if (string.Equals(entry.Source, "custom", StringComparison.OrdinalIgnoreCase) ||
                    entry.ImageUrl.StartsWith(CacheUrlPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    var localFile = ResolveLocalCacheFile(entry.ImageUrl);
                    if (localFile != null && File.Exists(localFile))
                    {
                        _cache[kv.Key] = entry;
                    }
                    else
                    {
                        dirty = true;
                    }
                }
                else if (string.Equals(entry.Source, "bundled", StringComparison.OrdinalIgnoreCase) &&
                         entry.ImageUrl.StartsWith("https://raidcmd.local/", StringComparison.OrdinalIgnoreCase))
                {
                    _cache[kv.Key] = entry;
                }
                else if (!string.IsNullOrWhiteSpace(entry.ImageUrl) &&
                         entry.ImageUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    _cache[kv.Key] = entry;
                }
                else
                {
                    dirty = true;
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"WikiImageService.LoadCache failed: {ex.Message}");
        }

        if (dirty) SaveCache();
    }

    private void SaveCache()
    {
        try
        {
            var dir = Path.GetDirectoryName(_cachePath)!;
            Directory.CreateDirectory(dir);
            var tmp = _cachePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_cache, CacheJsonOpts));
            File.Move(tmp, _cachePath, overwrite: true);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"WikiImageService.SaveCache failed: {ex.Message}");
        }
    }

    public WikiImageResult SaveCustomImage(string key, string ruName, string mapNorm, string kind, string sourceFile)
    {
        var ext = Path.GetExtension(sourceFile);
        if (string.IsNullOrWhiteSpace(ext) || !AllowedCustomExtensions.Contains(ext))
            throw new InvalidOperationException("Разрешены только изображения PNG, JPG, JPEG, WEBP или GIF.");

        var cacheKey = BuildCacheKey(kind, mapNorm, ruName);
        var hash = HashKey(cacheKey);
        var fileName = $"custom_{hash}_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}{ext.ToLowerInvariant()}";
        var dst = Path.Combine(_imgDir, fileName);
        File.Copy(sourceFile, dst, overwrite: true);

        string? oldCustomPath = null;
        var entry = new WikiCacheEntry
        {
            Key = key,
            ImageUrl = $"{CacheUrlPrefix}{fileName}",
            PageUrl = "",
            Title = ruName,
            Source = "custom",
            CachedAtUtc = DateTime.UtcNow
        };

        lock (_lock)
        {
            if (_cache.TryGetValue(cacheKey, out var prev) &&
                string.Equals(prev.Source, "custom", StringComparison.OrdinalIgnoreCase))
            {
                var prevPath = ResolveLocalCacheFile(prev.ImageUrl);
                if (prevPath != null && !string.Equals(prevPath, dst, StringComparison.OrdinalIgnoreCase))
                    oldCustomPath = prevPath;
            }
            _cache[cacheKey] = entry;
            SaveCache();
        }

        if (oldCustomPath != null)
        {
            try
            {
                if (File.Exists(oldCustomPath)) File.Delete(oldCustomPath);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"WikiImageService delete old custom failed: {ex.Message}");
            }
        }

        return entry.ToResult(key);
    }

    public async Task<WikiImageResult> LookupAsync(string key, string ruName, string rawKey, string mapNorm, string kind)
    {
        var cacheKey = BuildCacheKey(kind, mapNorm, ruName);
        lock (_lock)
        {
            if (_cache.TryGetValue(cacheKey, out var cached))
            {
                if (string.Equals(cached.Source, "none", StringComparison.OrdinalIgnoreCase))
                {
                    if (cached.CachedAtUtc.HasValue && (DateTime.UtcNow - cached.CachedAtUtc.Value) <= NoneEntryTtl)
                        return cached.ToResult(key);
                    _cache.Remove(cacheKey);
                }
                else if (string.Equals(cached.Source, "bundled", StringComparison.OrdinalIgnoreCase))
                {
                    return cached.ToResult(key);
                }
                else if (cached.ImageUrl.StartsWith(CacheUrlPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    var localFile = ResolveLocalCacheFile(cached.ImageUrl);
                    if (localFile != null && File.Exists(localFile))
                        return cached.ToResult(key);
                    _cache.Remove(cacheKey);
                }
            }
        }

        string? remoteUrl = null;
        string pageUrl = $"https://escapefromtarkov.fandom.com/ru/wiki/{Uri.EscapeDataString((ruName ?? "").Replace(' ', '_'))}";
        string foundTitle = ruName ?? "";
        string source = "wiki-local";

        var cleanRu = Regex.Replace(ruName ?? "", @"\(.*?\)", "").ToLowerInvariant().Replace('ё', 'е').Trim();

        // 1. Check EXACT pre-parsed EFT Wiki extract table index (fastest + most accurate!)
        if (kind == "extract" && _extractMap.TryGetValue(mapNorm ?? "", out var mapDict))
        {
            ExtractRef? hit = null;
            if (mapDict.TryGetValue(cleanRu, out var exact)) hit = exact;
            else
            {
                var partial = mapDict.FirstOrDefault(kv =>
                    kv.Key.Length >= 3 && (cleanRu.Contains(kv.Key) || kv.Key.Contains(cleanRu)));
                if (!string.IsNullOrEmpty(partial.Key)) hit = partial.Value;
            }

            if (hit != null)
            {
                if (!string.IsNullOrEmpty(hit.En))
                {
                    pageUrl = $"https://escapefromtarkov.fandom.com/wiki/{Uri.EscapeDataString(hit.En.Replace(' ', '_'))}";
                    foundTitle = $"{ruName} ({hit.En})";
                }
                if (!string.IsNullOrEmpty(hit.Local))
                {
                    var bundledRel = hit.Local.TrimStart('.').TrimStart('/');
                    var fullDisk = Path.Combine(AppContext.BaseDirectory, "ui", bundledRel.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(fullDisk))
                    {
                        var bundledEntry = new WikiCacheEntry
                        {
                            Key = key,
                            ImageUrl = $"https://raidcmd.local/{bundledRel}",
                            PageUrl = IsAllowedFandomUrl(pageUrl) ? pageUrl : "",
                            Title = foundTitle,
                            Source = "bundled",
                            CachedAtUtc = DateTime.UtcNow
                        };
                        lock (_lock) { _cache[cacheKey] = bundledEntry; }
                        return bundledEntry.ToResult(key);
                    }
                }
                if (!string.IsNullOrEmpty(hit.Img))
                {
                    remoteUrl = hit.Img;
                }
                else if (!string.IsNullOrEmpty(hit.File))
                {
                    var fRes = await TryExactFileNameAsync(EnApi, hit.File);
                    if (fRes != null) { remoteUrl = fRes.Value.url; pageUrl = fRes.Value.page; }
                }
                if (remoteUrl == null && !string.IsNullOrEmpty(hit.En))
                {
                    var eRes = await TryExactTitleAsync(EnApi, hit.En);
                    if (eRes == null) eRes = await SearchWikiFilesAsync(EnApi, hit.En, kind);
                    if (eRes != null) { remoteUrl = eRes.Value.url; pageUrl = eRes.Value.page; foundTitle = eRes.Value.title; }
                }
            }
        }

        // 2. Boss lookup
        if (remoteUrl == null && kind == "boss")
        {
            foreach (var kv in BossRuToEn)
            {
                if (cleanRu.Contains(kv.Key, StringComparison.OrdinalIgnoreCase))
                {
                    pageUrl = $"https://escapefromtarkov.fandom.com/wiki/{Uri.EscapeDataString(kv.Value)}";
                    var bRes = await TryExactTitleAsync(EnApi, kv.Value) ?? await SearchWikiFilesAsync(EnApi, kv.Value, kind);
                    if (bRes != null) { remoteUrl = bRes.Value.url; pageUrl = bRes.Value.page; foundTitle = bRes.Value.title; }
                    break;
                }
            }
        }

        // 2b. Quest wide-angle guide photo directly from task.wiki URL slug!
        if (remoteUrl == null && kind == "quest" && !string.IsNullOrEmpty(rawKey))
        {
            var slug = rawKey;
            var wIdx = rawKey.IndexOf("/wiki/", StringComparison.OrdinalIgnoreCase);
            if (wIdx >= 0) slug = Uri.UnescapeDataString(rawKey[(wIdx + 6)..]);
            var candidateUrl = rawKey.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? rawKey
                : $"https://escapefromtarkov.fandom.com/wiki/{Uri.EscapeDataString(slug)}";
            pageUrl = IsAllowedFandomUrl(candidateUrl) ? candidateUrl : "";
            var qRes = await TryQuestPageScreenshotAsync(EnApi, slug);
            if (qRes != null) { remoteUrl = qRes.Value.url; foundTitle = qRes.Value.title; }
        }

        // 3. Fallback search by rawKey slug / RU name
        if (remoteUrl == null && !string.IsNullOrEmpty(rawKey) && kind == "extract")
        {
            var m = Regex.Match(rawKey, @"ex_[a-z]+_(?:pmc|scav|coop)_(.+)", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                var slug = m.Groups[1].Value.Replace('_', ' ').Replace("zb", "ZB-").Replace("v ex", "V-Ex").Trim();
                var sRes = await TryExactTitleAsync(EnApi, slug) ?? await SearchWikiFilesAsync(EnApi, slug, kind);
                if (sRes != null) { remoteUrl = sRes.Value.url; pageUrl = sRes.Value.page; foundTitle = sRes.Value.title; }
            }
        }

        if (remoteUrl == null && !string.IsNullOrEmpty(cleanRu))
        {
            var ruRes = await SearchWikiFilesAsync(RuApi, ruName ?? cleanRu, kind);
            if (ruRes != null) { remoteUrl = ruRes.Value.url; pageUrl = ruRes.Value.page; foundTitle = ruRes.Value.title; }
        }

        if (!IsAllowedFandomUrl(pageUrl))
            pageUrl = "";

        // 4. Download via C# HttpClient WITH Referer header -> save locally so WebView2 NEVER hits 403!
        string localUrl = "";
        if (!string.IsNullOrEmpty(remoteUrl))
        {
            localUrl = await DownloadToLocalAsync(cacheKey, remoteUrl);
        }

        var finalEntry = new WikiCacheEntry
        {
            Key = key,
            ImageUrl = localUrl,
            PageUrl = pageUrl,
            Title = foundTitle,
            Source = string.IsNullOrEmpty(localUrl) ? "none" : source,
            CachedAtUtc = DateTime.UtcNow
        };
        lock (_lock)
        {
            _cache[cacheKey] = finalEntry;
            SaveCache();
        }
        return finalEntry.ToResult(key);
    }

    private async Task<string> DownloadToLocalAsync(string cacheKey, string remoteUrl)
    {
        try
        {
            using var resp = await ImgHttp.GetAsync(remoteUrl);
            if (!resp.IsSuccessStatusCode) return "";
            var bytes = await resp.Content.ReadAsByteArrayAsync();
            if (bytes.Length < 1000) return "";

            string ext = ".jpg";
            if (bytes.Length >= 4 && bytes[0] == 0x89 && bytes[1] == 0x50) ext = ".png";
            else if (bytes.Length >= 4 && bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46) ext = ".webp";

            var fileName = $"{HashKey(cacheKey)}{ext}";
            var dst = Path.Combine(_imgDir, fileName);
            await File.WriteAllBytesAsync(dst, bytes);
            return $"https://raidcmd-cache.local/wiki_imgs/{fileName}";
        }
        catch { return ""; }
    }

    private static async Task<(string url, string page, string title)?> TryExactFileNameAsync(string apiBase, string fileName)
    {
        try
        {
            var title = fileName.StartsWith("File:", StringComparison.OrdinalIgnoreCase) ? fileName : $"File:{fileName}";
            var infoUrl = $"{apiBase}?action=query&titles={Uri.EscapeDataString(title)}&prop=imageinfo&iiprop=url|size&iiurlwidth=560&format=json";
            return await ParseFirstImageInfoAsync(infoUrl);
        }
        catch { return null; }
    }

    private static async Task<(string url, string page, string title)?> TryExactTitleAsync(string apiBase, string query)
    {
        try
        {
            var cands = new[] { $"File:{query}.png", $"File:{query}.jpg", $"File:{query} Extraction.png", $"File:{query} extract.png" };
            var infoUrl = $"{apiBase}?action=query&titles={Uri.EscapeDataString(string.Join("|", cands))}&prop=imageinfo&iiprop=url|size&iiurlwidth=560&format=json";
            return await ParseFirstImageInfoAsync(infoUrl);
        }
        catch { return null; }
    }

    private static async Task<(string url, string page, string title)?> SearchWikiFilesAsync(string apiBase, string query, string kind)
    {
        try
        {
            var searchUrl = $"{apiBase}?action=query&list=search&srsearch={Uri.EscapeDataString(query)}&srnamespace=6&format=json&srlimit=8";
            var json = await ApiHttp.GetStringAsync(searchUrl);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("query", out var qEl) ||
                !qEl.TryGetProperty("search", out var sArr) ||
                sArr.GetArrayLength() == 0)
                return null;

            var cands = new List<string>();
            foreach (var item in sArr.EnumerateArray())
            {
                var title = item.TryGetProperty("title", out var tEl) ? (tEl.GetString() ?? "") : "";
                var low = title.ToLowerInvariant();
                if (!low.EndsWith(".png") && !low.EndsWith(".jpg") && !low.EndsWith(".jpeg") && !low.EndsWith(".webp")) continue;
                if (IsBadFileName(low, kind)) continue;
                if (kind == "extract" && (low.Contains("quest") || low.Contains("task") || low.Contains("stash"))) continue;
                cands.Add(title);
            }
            if (cands.Count == 0) return null;

            var qToks = Regex.Split(query.ToLowerInvariant(), @"[^a-zа-я0-9]+").Where(x => x.Length >= 2).ToArray();
            var ranked = cands.OrderByDescending(c => qToks.Count(t => c.ToLowerInvariant().Contains(t))).ThenBy(c => c.Length).Take(4);
            var infoUrl = $"{apiBase}?action=query&titles={Uri.EscapeDataString(string.Join("|", ranked))}&prop=imageinfo&iiprop=url|size&iiurlwidth=560&format=json";
            return await ParseFirstImageInfoAsync(infoUrl);
        }
        catch { return null; }
    }

    private static async Task<(string url, string page, string title)?> TryQuestPageScreenshotAsync(string apiBase, string pageSlug)
    {
        try
        {
            var parseUrl = $"{apiBase}?action=parse&page={Uri.EscapeDataString(pageSlug)}&prop=text&format=json";
            var json = await ApiHttp.GetStringAsync(parseUrl);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("parse", out var pEl) ||
                !pEl.TryGetProperty("text", out var tEl) ||
                !tEl.TryGetProperty("*", out var htmlEl))
                return null;
            var html = htmlEl.GetString() ?? "";

            // Look for guide-section wide-angle screenshots inside gallery/thumb images (match both data-src and src)
            foreach (Match m in Regex.Matches(html, @"(?:data-src|src)=""(https://static\.wikia\.nocookie\.net/[^""]+)""", RegexOptions.IgnoreCase))
            {
                if (!m.Groups[1].Success) continue;
                var url = m.Groups[1].Value;
                var low = url.ToLowerInvariant();
                if (IsBadFileName(low, "quest")) continue;
                if (low.Contains("questitem")) continue;
                // Prefer landscape wide screenshots (e.g. /scale-to-width-down/ or images)
                var upgraded = Regex.Replace(url, @"/scale-to-width-down/\d+", "/scale-to-width-down/560");
                return (upgraded, $"https://escapefromtarkov.fandom.com/wiki/{Uri.EscapeDataString(pageSlug)}", pageSlug.Replace('_', ' '));
            }
        }
        catch { }
        return null;
    }

    private static async Task<(string url, string page, string title)?> ParseFirstImageInfoAsync(string infoUrl)
    {
        var infoJson = await ApiHttp.GetStringAsync(infoUrl);
        using var infoDoc = JsonDocument.Parse(infoJson);
        if (!infoDoc.RootElement.TryGetProperty("query", out var iq) ||
            !iq.TryGetProperty("pages", out var pages))
            return null;

        foreach (var p in pages.EnumerateObject())
        {
            var pv = p.Value;
            if (!pv.TryGetProperty("imageinfo", out var iiArr) || iiArr.GetArrayLength() == 0) continue;
            var ii = iiArr[0];
            var width = ii.TryGetProperty("width", out var wEl) ? wEl.GetInt32() : 0;
            var height = ii.TryGetProperty("height", out var hEl) ? hEl.GetInt32() : 0;
            if (width < 260 || height < 140) continue;

            var thumbUrl = ii.TryGetProperty("thumburl", out var tu) ? (tu.GetString() ?? "") : "";
            var fullUrl = ii.TryGetProperty("url", out var fu) ? (fu.GetString() ?? "") : "";
            var descUrl = ii.TryGetProperty("descriptionurl", out var du) ? (du.GetString() ?? "") : "";
            var title = pv.TryGetProperty("title", out var pt) ? (pt.GetString() ?? "") : "";
            var url = !string.IsNullOrEmpty(thumbUrl) ? thumbUrl : fullUrl;
            if (!string.IsNullOrEmpty(url))
                return (url, descUrl, title);
        }
        return null;
    }

    private static string BuildCacheKey(string kind, string mapNorm, string ruName) =>
        $"{kind}:{mapNorm}:{ruName}".ToLowerInvariant().Replace('ё', 'е').Trim();

    private static string HashKey(string s)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(s));
        return Convert.ToHexString(bytes)[..14].ToLowerInvariant();
    }
}
