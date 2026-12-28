using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RaidCommand.Services;

public sealed class NewsPost
{
    public string Id { get; set; } = "";
    public string Source { get; set; } = "tg_ru";
    public string Tag { get; set; } = "НОВОСТЬ";
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public string PublishedUtc { get; set; } = "";
    public string Url { get; set; } = "";
    public string ImageUrl { get; set; } = "";
}

public sealed class PatchBlock
{
    public string Type { get; set; } = "li"; // "h" | "p" | "li"
    public string Text { get; set; } = "";
}

public sealed class PatchEntry
{
    public string Version { get; set; } = "";
    public string Lang { get; set; } = "ru";
    public List<PatchBlock> Blocks { get; set; } = new();
    public List<string> Items { get; set; } = new();
    public string Url { get; set; } = "";
}

public sealed class NewsFeed
{
    public int SchemaVersion { get; set; } = 2;
    public string FetchedUtc { get; set; } = "";
    public string Channel { get; set; } = "";
    public List<NewsPost> Posts { get; set; } = new();
    public List<PatchEntry> Patches { get; set; } = new();
    public string Error { get; set; } = "";
}

public sealed class NewsService
{
    private const string MirrorFeedUrl = "https://raw.githubusercontent.com/voff41kk/f-ckraid/news-feed/news_feed.json";
    private const string MirrorImagePathPrefix = "/voff41kk/f-ckraid/news-feed/img/";
    private const string TgRuUrl = "https://t.me/s/escapefromtarkovRU";
    private const string TgEnUrl = "https://t.me/s/escapefromtarkovEN";
    private const string RuWikiApi = "https://escapefromtarkov.fandom.com/ru/api.php";
    private const string RuChangelogPage = "История_изменений";
    private const string EnWikiApi = "https://escapefromtarkov.fandom.com/api.php";
    private const string EnChangelogPage = "Changelog";
    private const string ImgUrlPrefix = "https://raidcmd-cache.local/news_img/";
    private const int CurrentSchemaVersion = 3;
    private const int MaxPosts = 15;
    private const int MaxImagePosts = 8;
    private const int MaxPatches = 10;
    private const int MaxBlocksPerPatch = 220;
    private const long MaxImageBytes = 4 * 1024 * 1024;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan MirrorMaxAge = TimeSpan.FromHours(6);
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly Regex PostSplitRegex = new(
        @"data-post=""(escapefromtarkovRU|escapefromtarkovEN)/(\d{1,12})""",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex DateTimeRegex = new(
        @"datetime=""([^""]+)""",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex MsgTextRegex = new(
        @"tgme_widget_message_text[^>]*>([\s\S]*?)</div>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex MsgPhotoRegex = new(
        @"tgme_widget_message_photo_wrap[^>]*background-image:url\('([^']+)'\)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex PatchTagRegex = new(
        @"патч|обновлен|хотфикс|техническ|исправлен|установк|patch|hotfix|update",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex EventTagRegex = new(
        @"ивент|событ|вайп|сезон|event|wipe|untar",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex ServerTagRegex = new(
        @"сервер|неполадк|работ|server|maintenance",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private readonly string _cacheFile;
    private readonly string _imgDir;
    private readonly SemaphoreSlim _gate = new(1, 1);

    static NewsService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
    }

    public NewsService(string cacheDir)
    {
        _cacheFile = Path.Combine(cacheDir, "news_feed.json");
        _imgDir = Path.Combine(cacheDir, "news_img");
        try { Directory.CreateDirectory(_imgDir); } catch { }
    }

    public async Task<NewsFeed> GetFeedAsync(bool force = false)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var cached = TryReadCache();
            if (!force && cached != null && IsFresh(cached))
                return cached;

            var posts = new List<NewsPost>();
            var patches = new List<PatchEntry>();
            string channel = "";
            string lastErr = "";

            // 1) Primary source: GitHub CDN mirror (works in Russia without VPN)
            try
            {
                var mirror = await TryFetchMirrorAsync().ConfigureAwait(false);
                if (mirror != null)
                {
                    if (!string.IsNullOrWhiteSpace(mirror.Channel))
                        channel = mirror.Channel;
                    if (mirror.Posts.Count > 0)
                    {
                        posts = mirror.Posts;
                        await LocalizePostImagesAsync(posts).ConfigureAwait(false);
                    }
                    if (mirror.Patches.Count > 0)
                        patches = mirror.Patches;
                }
            }
            catch (Exception ex)
            {
                lastErr = ex.Message;
            }

            // 2) Fallback: direct Telegram fetch if mirror had no posts
            if (posts.Count == 0)
            {
                try
                {
                    (posts, channel) = await FetchTelegramAsync(TgRuUrl, "tg_ru", "escapefromtarkovRU").ConfigureAwait(false);
                    if (posts.Count == 0)
                        (posts, channel) = await FetchTelegramAsync(TgEnUrl, "tg_en", "escapefromtarkovEN").ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    lastErr = ex.Message;
                }
            }

            // 3) Fallback: direct EFT Wiki changelog if mirror had no patches
            if (patches.Count == 0)
            {
                try
                {
                    patches = await FetchChangelogAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    if (string.IsNullOrEmpty(lastErr)) lastErr = ex.Message;
                }
            }

            if (posts.Count > 0)
                posts = SortPostsNewestFirst(posts);

            if (posts.Count == 0 && patches.Count == 0 && cached != null)
            {
                cached.Error = "";
                return cached;
            }

            var feed = new NewsFeed
            {
                SchemaVersion = CurrentSchemaVersion,
                FetchedUtc = DateTime.UtcNow.ToString("o"),
                Channel = string.IsNullOrEmpty(channel) ? (cached?.Channel ?? "escapefromtarkovRU") : channel,
                Posts = posts.Count > 0 ? posts : (cached?.Posts ?? new List<NewsPost>()),
                Patches = patches.Count > 0 ? patches : (cached?.Patches ?? new List<PatchEntry>()),
                Error = (posts.Count == 0 && patches.Count == 0) ? (string.IsNullOrEmpty(lastErr) ? "empty" : "network") : ""
            };

            if (feed.Posts.Count > 0 || feed.Patches.Count > 0)
                WriteCache(feed);

            return feed;
        }
        finally
        {
            _gate.Release();
        }
    }

    private NewsFeed? TryReadCache()
    {
        try
        {
            if (!File.Exists(_cacheFile)) return null;
            var raw = File.ReadAllText(_cacheFile, Encoding.UTF8);
            var feed = JsonSerializer.Deserialize<NewsFeed>(raw, JsonOpts);
            if (feed == null) return null;
            feed.Posts ??= new();
            feed.Patches ??= new();
            return feed;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsFresh(NewsFeed f)
    {
        if (f.SchemaVersion < CurrentSchemaVersion) return false;
        if (f.Posts.Count == 0 && f.Patches.Count == 0) return false;
        if (!DateTime.TryParse(f.FetchedUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt))
            return false;
        return DateTime.UtcNow - dt.ToUniversalTime() <= CacheTtl;
    }

    private void WriteCache(NewsFeed feed)
    {
        try
        {
            var dir = Path.GetDirectoryName(_cacheFile);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = _cacheFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(feed, JsonOpts), new UTF8Encoding(false));
            File.Move(tmp, _cacheFile, overwrite: true);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"NewsService cache write failed: {ex.Message}");
        }
    }

    private async Task<(List<NewsPost> Posts, string Channel)> FetchTelegramAsync(string url, string sourceKey, string channelName)
    {
        var html = await Http.GetStringAsync(url).ConfigureAwait(false);
        var matches = PostSplitRegex.Matches(html);
        if (matches.Count == 0) return (new List<NewsPost>(), channelName);

        var rawItems = new List<(NewsPost Post, string ImgUrl)>();
        for (int i = matches.Count - 1; i >= 0 && rawItems.Count < MaxPosts; i--)
        {
            var m = matches[i];
            var ch = m.Groups[1].Value;
            var postId = m.Groups[2].Value;
            if (!Regex.IsMatch(postId, @"^[0-9]{1,12}$", RegexOptions.None, RegexTimeout)) continue;

            int start = m.Index;
            int end = (i + 1 < matches.Count) ? matches[i + 1].Index : html.Length;
            if (end <= start) continue;
            var chunk = html.Substring(start, Math.Min(end - start, 20000));

            var txtMatch = MsgTextRegex.Match(chunk);
            if (!txtMatch.Success) continue;

            var cleanText = CleanTgHtml(txtMatch.Groups[1].Value);
            if (cleanText.Length == 0) continue;
            if (cleanText.Length > 1800) cleanText = cleanText[..1800].TrimEnd() + "…";

            var firstLine = cleanText
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault() ?? cleanText;
            var title = firstLine.Length > 115 ? firstLine[..115].TrimEnd() + "…" : firstLine;

            var dtMatch = DateTimeRegex.Match(chunk);
            var published = dtMatch.Success ? dtMatch.Groups[1].Value : "";

            var imgMatch = MsgPhotoRegex.Match(chunk);
            var imgRaw = imgMatch.Success ? WebUtility.HtmlDecode(imgMatch.Groups[1].Value) : "";

            rawItems.Add((new NewsPost
            {
                Id = $"{sourceKey}_{postId}",
                Source = sourceKey,
                Tag = DetectTag(cleanText),
                Title = title,
                Text = cleanText,
                PublishedUtc = published,
                Url = $"https://t.me/{ch}/{postId}",
                ImageUrl = ""
            }, imgRaw));
        }

        // Download preview images for up to MaxImagePosts newest posts
        using var imgGate = new SemaphoreSlim(3);
        var dlTasks = new List<Task>();
        for (int i = 0; i < rawItems.Count && i < MaxImagePosts; i++)
        {
            var idx = i;
            var (post, imgRaw) = rawItems[idx];
            if (string.IsNullOrWhiteSpace(imgRaw)) continue;
            if (!IsAllowedImageUrl(imgRaw, out var uri)) continue;

            dlTasks.Add(Task.Run(async () =>
            {
                await imgGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    var localUrl = await DownloadImageAsync(post.Id, uri).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(localUrl))
                        post.ImageUrl = localUrl;
                }
                catch { }
                finally { imgGate.Release(); }
            }));
        }
        await Task.WhenAll(dlTasks).ConfigureAwait(false);

        return (rawItems.Select(x => x.Post).ToList(), channelName);
    }

    private async Task<NewsFeed?> TryFetchMirrorAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var url = $"{MirrorFeedUrl}?t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
        using var resp = await Http.GetAsync(url, cts.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        var raw = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var feed = JsonSerializer.Deserialize<NewsFeed>(raw, JsonOpts);
        if (feed == null) return null;
        feed.Posts ??= new();
        feed.Patches ??= new();

        if (!DateTime.TryParse(feed.FetchedUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt))
            return null;
        if (DateTime.UtcNow - dt.ToUniversalTime() > MirrorMaxAge)
            return null;

        return feed;
    }

    private async Task LocalizePostImagesAsync(List<NewsPost> posts)
    {
        using var imgGate = new SemaphoreSlim(3);
        var dlTasks = new List<Task>();
        for (int i = 0; i < posts.Count; i++)
        {
            var post = posts[i];
            if (string.IsNullOrWhiteSpace(post.ImageUrl)) continue;
            if (post.ImageUrl.StartsWith(ImgUrlPrefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (i >= MaxImagePosts || !IsAllowedImageUrl(post.ImageUrl, out var uri))
            {
                post.ImageUrl = "";
                continue;
            }

            dlTasks.Add(Task.Run(async () =>
            {
                await imgGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    var localUrl = await DownloadImageAsync(post.Id, uri).ConfigureAwait(false);
                    post.ImageUrl = localUrl;
                }
                catch
                {
                    post.ImageUrl = "";
                }
                finally { imgGate.Release(); }
            }));
        }
        if (dlTasks.Count > 0)
            await Task.WhenAll(dlTasks).ConfigureAwait(false);
    }

    private static List<NewsPost> SortPostsNewestFirst(List<NewsPost> posts)
    {
        return posts
            .OrderByDescending(p =>
                DateTime.TryParse(p.PublishedUtc, null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt)
                    ? dt.ToUniversalTime()
                    : DateTime.MinValue)
            .ThenByDescending(p =>
            {
                var idx = p.Id.LastIndexOf('_');
                return idx >= 0 && long.TryParse(p.Id[(idx + 1)..], out var num) ? num : 0L;
            })
            .Take(MaxPosts)
            .ToList();
    }

    private static bool IsAllowedImageUrl(string raw, out Uri uri)
    {
        uri = null!;
        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var u)) return false;
        if (u.Scheme != Uri.UriSchemeHttps) return false;
        var host = u.Host;
        if (host.Equals("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase))
        {
            if (!u.AbsolutePath.StartsWith(MirrorImagePathPrefix, StringComparison.OrdinalIgnoreCase))
                return false;
            uri = u;
            return true;
        }
        if (!host.EndsWith(".telesco.pe", StringComparison.OrdinalIgnoreCase) &&
            !host.EndsWith(".telegram.org", StringComparison.OrdinalIgnoreCase) &&
            !host.EndsWith(".cdn-telegram.org", StringComparison.OrdinalIgnoreCase))
            return false;
        uri = u;
        return true;
    }

    private async Task<string> DownloadImageAsync(string postKey, Uri uri)
    {
        var safePost = new string(postKey.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
        if (safePost.Length == 0) return "";

        var ext = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
        if (ext is not (".jpg" or ".jpeg" or ".png" or ".webp")) ext = ".jpg";
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(uri.AbsoluteUri)))[..10].ToLowerInvariant();
        var file = $"{safePost}_{hash}{ext}";
        var path = Path.Combine(_imgDir, file);

        if (!File.Exists(path))
        {
            using var resp = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return "";
            if ((resp.Content.Headers.ContentLength ?? 0) > MaxImageBytes) return "";
            using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var ms = new MemoryStream();
            var buf = new byte[16384];
            long total = 0;
            int read;
            while ((read = await stream.ReadAsync(buf).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > MaxImageBytes) return "";
                ms.Write(buf, 0, read);
            }
            var bytes = ms.ToArray();
            if (bytes.Length < 1024) return "";
            var tmp = path + ".tmp";
            await File.WriteAllBytesAsync(tmp, bytes).ConfigureAwait(false);
            File.Move(tmp, path, overwrite: true);
        }

        return ImgUrlPrefix + file;
    }

    private async Task<List<PatchEntry>> FetchChangelogAsync()
    {
        try
        {
            var ru = await FetchWikiChangelogAsync(RuWikiApi, RuChangelogPage, "ru").ConfigureAwait(false);
            if (ru.Count > 0) return ru;
        }
        catch { }

        return await FetchWikiChangelogAsync(EnWikiApi, EnChangelogPage, "en").ConfigureAwait(false);
    }

    private async Task<List<PatchEntry>> FetchWikiChangelogAsync(string apiBase, string pageTitle, string lang)
    {
        var secUrl = $"{apiBase}?action=parse&page={Uri.EscapeDataString(pageTitle)}&prop=sections&format=json&redirects=1";
        var secJson = await Http.GetStringAsync(secUrl).ConfigureAwait(false);
        var targets = new List<(string Index, string Title)>();

        using (var doc = JsonDocument.Parse(secJson))
        {
            if (!doc.RootElement.TryGetProperty("parse", out var parse) ||
                !parse.TryGetProperty("sections", out var sections))
                return new List<PatchEntry>();

            foreach (var s in sections.EnumerateArray())
            {
                var lvl = s.TryGetProperty("level", out var lvEl) ? lvEl.ToString() : "";
                if (lvl != "2") continue;
                var idx = s.TryGetProperty("index", out var ixEl) ? ixEl.ToString() : "";
                var line = s.TryGetProperty("line", out var lnEl) ? (lnEl.GetString() ?? "") : "";
                if (string.IsNullOrWhiteSpace(idx) || string.IsNullOrWhiteSpace(line)) continue;
                targets.Add((idx, StripTags(line)));
                if (targets.Count >= MaxPatches) break;
            }
        }

        if (targets.Count == 0) return new List<PatchEntry>();

        var results = new PatchEntry?[targets.Count];
        using var gate = new SemaphoreSlim(3);
        var tasks = new List<Task>();
        for (int i = 0; i < targets.Count; i++)
        {
            var slot = i;
            var (idx, title) = targets[slot];
            tasks.Add(Task.Run(async () =>
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    var u = $"{apiBase}?action=parse&page={Uri.EscapeDataString(pageTitle)}&section={Uri.EscapeDataString(idx)}&prop=text&format=json&redirects=1&disablelimitreport=1&disableeditsection=1";
                    var json = await Http.GetStringAsync(u).ConfigureAwait(false);
                    using var d = JsonDocument.Parse(json);
                    if (!d.RootElement.TryGetProperty("parse", out var p) ||
                        !p.TryGetProperty("text", out var t) ||
                        !t.TryGetProperty("*", out var star))
                        return;

                    var html = star.GetString() ?? "";
                    var blocks = ParsePatchHtmlToBlocks(html);
                    if (blocks.Count == 0) return;
                    results[slot] = new PatchEntry
                    {
                        Version = title,
                        Lang = lang,
                        Blocks = blocks,
                        Items = blocks.Where(b => b.Type == "li").Select(b => b.Text).ToList(),
                        Url = ""
                    };
                }
                catch { }
                finally { gate.Release(); }
            }));
        }
        await Task.WhenAll(tasks).ConfigureAwait(false);

        return results.Where(r => r != null && r.Blocks.Count > 0).Select(r => r!).ToList();
    }

    private static List<PatchBlock> ParsePatchHtmlToBlocks(string html)
    {
        // Skip any MediaWiki <div id="toc"> injected before the section headline
        var hlIdx = html.IndexOf("class=\"mw-headline\"", StringComparison.OrdinalIgnoreCase);
        if (hlIdx >= 0)
        {
            var h2End = html.IndexOf("</h2>", hlIdx, StringComparison.OrdinalIgnoreCase);
            if (h2End >= 0) html = html[(h2End + 5)..];
        }

        var o = RegexOptions.IgnoreCase | RegexOptions.Singleline;
        html = Regex.Replace(html, @"<!--[\s\S]*?-->", "", RegexOptions.Singleline, RegexTimeout);
        html = Regex.Replace(html, @"<(script|style|noscript|table)\b[\s\S]*?</\1>", "", o, RegexTimeout);
        html = Regex.Replace(html, @"<sup\b[\s\S]*?</sup>", "", o, RegexTimeout);
        html = Regex.Replace(html, @"<h[34][^>]*>([\s\S]*?)</h[34]>", "\n@@H@@$1\n", o, RegexTimeout);
        html = Regex.Replace(html, @"<li[^>]*>", "\n@@L@@", o, RegexTimeout);
        html = Regex.Replace(html, @"</p>|</li>|</ul>|</ol>|</div>|<br\s*/?>|<p[^>]*>|<ul[^>]*>|<ol[^>]*>|<div[^>]*>", "\n", o, RegexTimeout);

        var blocks = new List<PatchBlock>();
        foreach (var rawLine in html.Split('\n'))
        {
            if (blocks.Count >= MaxBlocksPerPatch) break;
            var line = rawLine.Trim();
            if (line.Length == 0) continue;

            string type = "p";
            if (line.StartsWith("@@H@@", StringComparison.Ordinal))
            {
                type = "h";
                line = line[5..];
            }
            else if (line.StartsWith("@@L@@", StringComparison.Ordinal))
            {
                type = "li";
                line = line[5..];
            }

            var text = StripTags(line);
            text = Regex.Replace(text, @"\s+", " ", RegexOptions.None, RegexTimeout).Trim();
            text = text.Replace("[править]", "").Replace("[edit]", "").Trim();
            if (text.Length == 0 || (type == "p" && text.Length <= 3)) continue;
            if (text.Length > 600) text = text[..600].TrimEnd() + "…";

            blocks.Add(new PatchBlock { Type = type, Text = text });
        }
        return blocks;
    }

    private static string CleanTgHtml(string html)
    {
        var s = Regex.Replace(html, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase, RegexTimeout);
        s = Regex.Replace(s, @"</p>", "\n", RegexOptions.IgnoreCase, RegexTimeout);
        s = Regex.Replace(s, @"<[^>]+>", "", RegexOptions.None, RegexTimeout);
        s = WebUtility.HtmlDecode(s);
        s = s.Replace("\r\n", "\n").Replace('\r', '\n');
        s = Regex.Replace(s, @"[ \t]+\n", "\n", RegexOptions.None, RegexTimeout);
        s = Regex.Replace(s, @"\n{3,}", "\n\n", RegexOptions.None, RegexTimeout);
        return s.Trim();
    }

    private static string StripTags(string s) =>
        WebUtility.HtmlDecode(Regex.Replace(s, @"<[^>]+>", "", RegexOptions.None, RegexTimeout)).Trim();

    private static string DetectTag(string text)
    {
        if (PatchTagRegex.IsMatch(text)) return "ПАТЧ";
        if (EventTagRegex.IsMatch(text)) return "ИВЕНТ";
        if (ServerTagRegex.IsMatch(text)) return "СЕРВЕРЫ";
        return "НОВОСТЬ";
    }
}
