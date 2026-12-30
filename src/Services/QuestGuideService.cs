using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RaidCommand.Services;

public sealed class QuestGuideBlock
{
    public string T { get; set; } = "p"; // p | h | li
    public string Text { get; set; } = "";
}

public sealed class QuestGuideSection
{
    public string Title { get; set; } = "";
    public List<QuestGuideBlock> Blocks { get; set; } = new();
}

public sealed class QuestGuideImage
{
    public string Url { get; set; } = "";
    public string Caption { get; set; } = "";
}

public sealed class QuestGuide
{
    public string TaskId { get; set; } = "";
    public bool Found { get; set; }
    public string Lang { get; set; } = "";
    public string PageTitle { get; set; } = "";
    public string FetchedUtc { get; set; } = "";
    public string Error { get; set; } = "";
    public List<QuestGuideSection> Sections { get; set; } = new();
    public List<QuestGuideImage> Images { get; set; } = new();
}

/// <summary>
/// Collects quest walkthrough text + screenshots (public EFT Wiki MediaWiki API) once and caches everything locally
/// in %APPDATA%\RaidCommand\cache\quest_guides\ so the player never has to leave the app (works offline afterwards).
/// </summary>
public sealed class QuestGuideService
{
    private const string RuApi = "https://escapefromtarkov.fandom.com/ru/api.php";
    private const string EnApi = "https://escapefromtarkov.fandom.com/api.php";
    private const string ImgUrlPrefix = "https://raidcmd-cache.local/quest_guides/img/";
    private const int MaxImages = 14;
    private const long MaxImageBytes = 6 * 1024 * 1024;

    private static readonly TimeSpan FoundTtl = TimeSpan.FromDays(30);
    private static readonly TimeSpan MissTtl = TimeSpan.FromHours(12);
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

    private static readonly HttpClient ApiHttp = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly HttpClient ImgHttp = new() { Timeout = TimeSpan.FromSeconds(30) };

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly Regex AllowedSectionRegex = new(
        @"выполнени|прохожден|guide|walkthrough|важно|notes?$|important|tips|совет",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex SkippedSectionRegex = new(
        @"диалог|dialogue|цел[ьи]|objective|наград|reward|галере|gallery|ссылк|see also|references|содержан|contents",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex BadImageNameRegex = new(
        @"icon|logo|wordmark|avatar|portrait|trader|flag|medal|roubles|xp[._-]|\.svg|questmark|spinner|placeholder|badge|banner",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex TaskIdRegex = new(@"^[0-9a-z_-]{4,64}\z", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly string _dir;
    private readonly string _imgDir;
    private readonly ConcurrentDictionary<string, Task<QuestGuide>> _inflight = new(StringComparer.OrdinalIgnoreCase);

    static QuestGuideService()
    {
        const string ua = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36";
        ApiHttp.DefaultRequestHeaders.UserAgent.ParseAdd(ua);
        ImgHttp.DefaultRequestHeaders.UserAgent.ParseAdd(ua);
        ImgHttp.DefaultRequestHeaders.Referrer = new Uri("https://escapefromtarkov.fandom.com/");
        ImgHttp.DefaultRequestHeaders.Accept.ParseAdd("image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
    }

    public QuestGuideService(string cacheDir)
    {
        _dir = Path.Combine(cacheDir, "quest_guides");
        _imgDir = Path.Combine(_dir, "img");
        try { Directory.CreateDirectory(_imgDir); } catch { }
    }

    public Task<QuestGuide> GetAsync(string taskId, string ruName, string wikiUrl, bool force)
    {
        if (string.IsNullOrWhiteSpace(taskId) || !TaskIdRegex.IsMatch(taskId))
            return Task.FromResult(new QuestGuide { TaskId = taskId ?? "", Error = "bad_id" });

        return _inflight.GetOrAdd(taskId, id => Task.Run(async () =>
        {
            try { return await LoadOrFetchAsync(id, ruName ?? "", wikiUrl ?? "", force).ConfigureAwait(false); }
            finally { _inflight.TryRemove(id, out _); }
        }));
    }

    private string CachePath(string taskId) => Path.Combine(_dir, taskId + ".json");

    private QuestGuide? TryReadCache(string taskId)
    {
        try
        {
            var p = CachePath(taskId);
            if (!File.Exists(p)) return null;
            var g = JsonSerializer.Deserialize<QuestGuide>(File.ReadAllText(p, Encoding.UTF8), JsonOpts);
            if (g == null) return null;
            if (!DateTime.TryParse(g.FetchedUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out var when))
                return null;
            var ttl = g.Found ? FoundTtl : MissTtl;
            if (DateTime.UtcNow - when.ToUniversalTime() > ttl) return null;
            if (g.Found && g.Images.Any(i => !ImageExists(i.Url))) return null;
            return g;
        }
        catch { return null; }
    }

    private bool ImageExists(string url)
    {
        if (!url.StartsWith(ImgUrlPrefix, StringComparison.Ordinal)) return true;
        var file = Path.GetFileName(url[ImgUrlPrefix.Length..]);
        return File.Exists(Path.Combine(_imgDir, file));
    }

    private async Task<QuestGuide> LoadOrFetchAsync(string taskId, string ruName, string wikiUrl, bool force)
    {
        if (!force)
        {
            var cached = TryReadCache(taskId);
            if (cached != null) return cached;
        }

        var candidates = new List<(string Api, string Title, string Lang)>();
        var clean = Regex.Replace(ruName, @"\s*\[[^\]]*\]\s*", " ").Trim();
        if (clean.Length > 0)
        {
            candidates.Add((RuApi, clean.Replace(' ', '_'), "ru"));
            var guillemet = Regex.Replace(clean, "\"([^\"]+)\"", "«$1»");
            if (!string.Equals(guillemet, clean, StringComparison.Ordinal))
                candidates.Add((RuApi, guillemet.Replace(' ', '_'), "ru"));
        }
        var enTitle = ExtractEnTitle(wikiUrl);
        if (enTitle.Length > 0) candidates.Add((EnApi, enTitle, "en"));

        QuestGuide? best = null;
        string lastError = "";
        foreach (var (api, title, lang) in candidates)
        {
            try
            {
                var html = await FetchParsedHtmlAsync(api, title).ConfigureAwait(false);
                if (string.IsNullOrEmpty(html)) continue;

                var guide = new QuestGuide
                {
                    TaskId = taskId,
                    Lang = lang,
                    PageTitle = title.Replace('_', ' '),
                    FetchedUtc = DateTime.UtcNow.ToString("o"),
                    Sections = ExtractSections(html)
                };
                var imgs = ExtractImageCandidates(html);
                guide.Images = await DownloadImagesAsync(taskId, imgs).ConfigureAwait(false);
                guide.Found = guide.Sections.Count > 0 || guide.Images.Count > 0;
                if (!guide.Found) continue;

                if (best == null)
                {
                    best = guide;
                    // If primary (RU) already has BOTH walkthrough sections AND screenshots, skip EN fetch
                    if (best.Sections.Count > 0 && best.Images.Count > 0) break;
                }
                else
                {
                    // Never overwrite Russian walkthrough text with English; only fill missing sections
                    if (best.Sections.Count == 0 && guide.Sections.Count > 0)
                    {
                        best.Sections = guide.Sections;
                        best.Lang = best.Images.Count > 0 ? "ru+en" : lang;
                    }
                    if (best.Images.Count < MaxImages && guide.Images.Count > 0)
                    {
                        var have = new HashSet<string>(best.Images.Select(i => i.Url), StringComparer.OrdinalIgnoreCase);
                        foreach (var img in guide.Images)
                        {
                            if (best.Images.Count >= MaxImages) break;
                            if (have.Add(img.Url)) best.Images.Add(img);
                        }
                    }
                    if (best.Sections.Count > 0 && best.Images.Count > 0) break;
                }
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
            }
        }

        best ??= new QuestGuide
        {
            TaskId = taskId,
            Found = false,
            FetchedUtc = DateTime.UtcNow.ToString("o"),
            Error = string.IsNullOrEmpty(lastError) ? "not_found" : "network"
        };

        // Do not cache transient network failures as "not found"
        if (best.Found || best.Error != "network")
            WriteCache(best);
        return best;
    }

    private void WriteCache(QuestGuide g)
    {
        try
        {
            Directory.CreateDirectory(_dir);
            var tmp = CachePath(g.TaskId) + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(g, JsonOpts), new UTF8Encoding(false));
            File.Move(tmp, CachePath(g.TaskId), overwrite: true);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"QuestGuide cache write failed: {ex.Message}");
        }
    }

    private static string ExtractEnTitle(string wikiUrl)
    {
        if (string.IsNullOrWhiteSpace(wikiUrl)) return "";
        if (!Uri.TryCreate(wikiUrl, UriKind.Absolute, out var u)) return "";
        if (u.Scheme != Uri.UriSchemeHttps) return "";
        if (!u.Host.Equals("escapefromtarkov.fandom.com", StringComparison.OrdinalIgnoreCase) &&
            !u.Host.EndsWith(".fandom.com", StringComparison.OrdinalIgnoreCase)) return "";
        var seg = u.AbsolutePath.Trim('/').Split('/').LastOrDefault() ?? "";
        return Uri.UnescapeDataString(seg);
    }

    private static async Task<string?> FetchParsedHtmlAsync(string api, string title)
    {
        var url = $"{api}?action=parse&page={Uri.EscapeDataString(title)}&prop=text&format=json&redirects=1&disablelimitreport=1&disableeditsection=1";
        using var resp = await ApiHttp.GetAsync(url).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        var json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("error", out _)) return null;
        if (!doc.RootElement.TryGetProperty("parse", out var parse)) return null;
        if (!parse.TryGetProperty("text", out var text)) return null;
        return text.TryGetProperty("*", out var star) ? star.GetString() : null;
    }

    private static List<QuestGuideSection> ExtractSections(string html)
    {
        var all = new List<(string Title, string Html)>();
        var chunks = Regex.Split(html, @"(?=<h2[\s>])", RegexOptions.IgnoreCase, RegexTimeout);
        foreach (var chunk in chunks)
        {
            if (!chunk.StartsWith("<h2", StringComparison.OrdinalIgnoreCase)) continue;
            var m = Regex.Match(chunk, @"<h2[^>]*>(.*?)</h2>", RegexOptions.IgnoreCase | RegexOptions.Singleline, RegexTimeout);
            if (!m.Success) continue;
            var title = StripTags(m.Groups[1].Value).Replace("[править]", "").Replace("[edit]", "").Trim();
            if (title.Length == 0) continue;
            all.Add((title, chunk[(m.Index + m.Length)..]));
        }

        var picked = all.Where(s => AllowedSectionRegex.IsMatch(s.Title)).ToList();
        if (picked.Count == 0)
            picked = all.Where(s => !SkippedSectionRegex.IsMatch(s.Title)).ToList();

        var result = new List<QuestGuideSection>();
        int totalBlocks = 0;
        foreach (var (title, body) in picked)
        {
            var blocks = HtmlToBlocks(body);
            if (blocks.Count == 0) continue;
            if (totalBlocks + blocks.Count > 160)
                blocks = blocks.Take(Math.Max(0, 160 - totalBlocks)).ToList();
            if (blocks.Count == 0) break;
            totalBlocks += blocks.Count;
            result.Add(new QuestGuideSection { Title = title, Blocks = blocks });
        }
        return result;
    }

    private static string StripTags(string s) =>
        System.Net.WebUtility.HtmlDecode(Regex.Replace(s, "<[^>]+>", "", RegexOptions.None, RegexTimeout)).Trim();

    private static List<QuestGuideBlock> HtmlToBlocks(string html)
    {
        var o = RegexOptions.IgnoreCase | RegexOptions.Singleline;
        html = Regex.Replace(html, @"<!--.*?-->", "", RegexOptions.Singleline, RegexTimeout);
        html = Regex.Replace(html, @"<(script|style|table|noscript|figure)\b.*?</\1>", "", o, RegexTimeout);
        html = Regex.Replace(html, @"<sup\b.*?</sup>", "", o, RegexTimeout);
        html = Regex.Replace(html, @"<h3[^>]*>(.*?)</h3>", "\n@@H@@$1\n", o, RegexTimeout);
        html = Regex.Replace(html, @"<li[^>]*>", "\n@@L@@", o, RegexTimeout);
        html = Regex.Replace(html, @"</p>|<br\s*/?>|</li>|</ul>|</ol>|</div>|<p[^>]*>|<ul[^>]*>|<ol[^>]*>|<div[^>]*>", "\n", o, RegexTimeout);
        html = Regex.Replace(html, "<[^>]+>", "", RegexOptions.None, RegexTimeout);
        html = System.Net.WebUtility.HtmlDecode(html);

        var blocks = new List<QuestGuideBlock>();
        foreach (var raw in html.Split('\n'))
        {
            var line = Regex.Replace(raw, @"\s+", " ").Trim();
            if (line.Length == 0) continue;
            string t = "p";
            if (line.StartsWith("@@H@@")) { t = "h"; line = line[5..].Trim(); }
            else if (line.StartsWith("@@L@@")) { t = "li"; line = line[5..].Trim(); }
            line = line.Replace("[править]", "").Replace("[edit]", "").Trim();
            if (line.Length < 3) continue;
            if (line.Length > 700) line = line[..700] + "…";
            blocks.Add(new QuestGuideBlock { T = t, Text = line });
            if (blocks.Count >= 120) break;
        }
        return blocks;
    }

    private sealed record ImgCandidate(string Url, string Name, string Caption);

    private static List<ImgCandidate> ExtractImageCandidates(string html)
    {
        var mainList = new List<ImgCandidate>();
        var infoboxList = new List<ImgCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Locate portable-infobox ranges so quest banners/trader art never precede real location screenshots
        var infoboxRanges = new List<(int Start, int End)>();
        try
        {
            foreach (Match am in Regex.Matches(html, @"<aside\b[^>]*portable-infobox[^>]*>.*?</aside>", RegexOptions.IgnoreCase | RegexOptions.Singleline, RegexTimeout))
                infoboxRanges.Add((am.Index, am.Index + am.Length));
        }
        catch { }

        bool InInfobox(int pos) => infoboxRanges.Any(r => pos >= r.Start && pos < r.End);

        foreach (Match m in Regex.Matches(html, @"<img\b[^>]*>", RegexOptions.IgnoreCase, RegexTimeout))
        {
            var tag = m.Value;
            string Attr(string n)
            {
                var am = Regex.Match(tag, n + @"\s*=\s*""([^""]*)""", RegexOptions.IgnoreCase, RegexTimeout);
                return am.Success ? System.Net.WebUtility.HtmlDecode(am.Groups[1].Value) : "";
            }

            var url = Attr("data-src");
            if (url.Length == 0) url = Attr("src");
            if (!Uri.TryCreate(url, UriKind.Absolute, out var imgUri) ||
                imgUri.Scheme != Uri.UriSchemeHttps ||
                !imgUri.Host.Equals("static.wikia.nocookie.net", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            url = imgUri.AbsoluteUri;

            if (int.TryParse(Attr("width"), out var w) && w > 0 && w < 150) continue;

            var key = Attr("data-image-name");
            if (key.Length == 0) key = Attr("data-image-key");
            if (key.Length == 0)
            {
                var fm = Regex.Match(url, @"/([^/]+\.(?:png|jpe?g|webp|gif))/revision", RegexOptions.IgnoreCase, RegexTimeout);
                key = fm.Success ? Uri.UnescapeDataString(fm.Groups[1].Value) : "";
            }
            if (key.Length == 0) continue;
            if (BadImageNameRegex.IsMatch(key)) continue;
            if (!seen.Add(key)) continue;

            url = Regex.Replace(url, @"/scale-to-width-down/\d+", "", RegexOptions.IgnoreCase, RegexTimeout);
            url = Regex.Replace(url, @"/revision/latest/smart/width/\d+/height/\d+", "/revision/latest", RegexOptions.IgnoreCase, RegexTimeout);
            url = url.Replace("/revision/latest", "/revision/latest/scale-to-width-down/960", StringComparison.OrdinalIgnoreCase);

            var cleanFileCap = Path.GetFileNameWithoutExtension(key).Replace('_', ' ').Trim();
            var alt = Regex.Replace(Attr("alt"), @"\s+", " ").Trim();
            var cap = alt.Length is >= 4 and <= 120 && !alt.Contains('.') && !string.Equals(alt, key, StringComparison.OrdinalIgnoreCase)
                ? alt
                : cleanFileCap;

            var cand = new ImgCandidate(url, key, cap);
            if (InInfobox(m.Index))
                infoboxList.Add(cand);
            else if (mainList.Count < MaxImages + 6)
                mainList.Add(cand);
        }

        mainList.AddRange(infoboxList);
        return mainList.Take(MaxImages + 6).ToList();
    }

    private async Task<List<QuestGuideImage>> DownloadImagesAsync(string taskId, List<ImgCandidate> cands)
    {
        var results = new QuestGuideImage?[Math.Min(cands.Count, MaxImages + 6)];
        using var gate = new SemaphoreSlim(4);
        var tasks = new List<Task>();
        for (int i = 0; i < results.Length; i++)
        {
            int idx = i;
            var c = cands[idx];
            tasks.Add(Task.Run(async () =>
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    var ext = Path.GetExtension(c.Name).ToLowerInvariant();
                    if (ext is not (".png" or ".jpg" or ".jpeg" or ".webp" or ".gif")) ext = ".jpg";
                    var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(c.Url)))[..10].ToLowerInvariant();
                    var file = $"{taskId}_{hash}{ext}";
                    var path = Path.Combine(_imgDir, file);
                    if (!File.Exists(path))
                    {
                        using var resp = await ImgHttp.GetAsync(c.Url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                        if (!resp.IsSuccessStatusCode) return;
                        if ((resp.Content.Headers.ContentLength ?? 0) > MaxImageBytes) return;
                        var bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        if (bytes.Length < 4000 || bytes.Length > MaxImageBytes) return;
                        var tmp = path + ".tmp";
                        await File.WriteAllBytesAsync(tmp, bytes).ConfigureAwait(false);
                        File.Move(tmp, path, overwrite: true);
                    }
                    results[idx] = new QuestGuideImage { Url = ImgUrlPrefix + file, Caption = c.Caption };
                }
                catch { }
                finally { gate.Release(); }
            }));
        }
        await Task.WhenAll(tasks).ConfigureAwait(false);
        return results.Where(r => r != null).Select(r => r!).Take(MaxImages).ToList();
    }
}
