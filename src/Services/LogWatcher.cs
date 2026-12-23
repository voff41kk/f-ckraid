using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace RaidCommand.Services;

public sealed record RaidEvent(string MapNormalized, string RawMap, bool IsRaidEnd, DateTime Timestamp);
public sealed record QuestLogEvent(string TaskId, string Status, DateTime Timestamp);

public sealed class LogWatcher : IDisposable
{
    private static readonly Dictionary<string, string> MapAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bigmap"] = "customs",
        ["customs"] = "customs",
        ["factory4_day"] = "factory",
        ["factory4_night"] = "factory",
        ["factory"] = "factory",
        ["woods"] = "woods",
        ["shoreline"] = "shoreline",
        ["interchange"] = "interchange",
        ["rezervbase"] = "reserve",
        ["reserve"] = "reserve",
        ["lighthouse"] = "lighthouse",
        ["tarkovstreets"] = "streets-of-tarkov",
        ["streets"] = "streets-of-tarkov",
        ["laboratory"] = "the-lab",
        ["labs"] = "the-lab",
        ["sandbox"] = "ground-zero",
        ["sandbox_high"] = "ground-zero",
        ["sandbox_start"] = "ground-zero",
        ["groundzero"] = "ground-zero",
        ["labyrinth"] = "the-labyrinth",
        ["terminal"] = "terminal",
        ["icebreaker"] = "icebreaker"
    };

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);

    // EFT application.log map matching lines
    private static readonly Regex LocationRegex = new(
        @"(?:Location|location|shortId|sceneName)""?\s*[:=]\s*""?(bigmap|factory4_day|factory4_night|Woods|Shoreline|Interchange|RezervBase|Lighthouse|TarkovStreets|laboratory|Sandbox_high|Sandbox_start|Sandbox|Labyrinth|Terminal|Icebreaker)""?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex SceneLoadingRegex = new(
        @"(?:Loading map|LoadScene|PrepareGame|GameStarted).*?(bigmap|factory4_day|factory4_night|Woods|Shoreline|Interchange|RezervBase|Lighthouse|TarkovStreets|laboratory|Sandbox_high|Sandbox_start|Sandbox|Labyrinth|Terminal|Icebreaker)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    // EFT notification / quest templateId patterns (24-hex ObjectId)
    private static readonly Regex QuestTemplateRegex = new(
        @"([0-9a-f]{24})\s+(startedMessageText|completeMessageText|successMessageText|failMessageText)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex QuestExplicitRegex = new(
        @"(?:QuestId|questId|taskId)""?\s*[:=]\s*""?([0-9a-f]{24})""?.*?(?:Status|status)""?\s*[:=]\s*""?(Started|Complete|Completed|Success|Failed|Fail)""?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex RaidEndRegex = new(
        @"GameEnded|exitStatus|LocalGameWorld\.Dispose|NetworkGameSession\.Dispose|LeaveGame",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex BackendModeRegex = new(
        @"gw-(pvp-season|pve|pvp)\.escapefromtarkov",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    // Strictly scoped to a single flat JSON object (no Singleline, no nested braces) with both field orders
    private static readonly Regex NotificationTypeRegex = new(
        @"\{[^{}]*?""type""\s*:\s*(10|11|12)\b[^{}]*?""templateId""\s*:\s*""([0-9a-f]{24})""|\{[^{}]*?""templateId""\s*:\s*""([0-9a-f]{24})""[^{}]*?""type""\s*:\s*(10|11|12)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex LineTimestampRegex = new(
        @"^(\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}(?:\.\d+)?)",
        RegexOptions.Compiled, RegexTimeout);

    private CancellationTokenSource? _cts;
    private Task? _pollTask;
    private readonly object _offsetLock = new();
    private readonly object _stateLock = new();
    private string _logsRoot = "";
    private readonly Dictionary<string, long> _fileOffsets = new(StringComparer.OrdinalIgnoreCase);

    public string CurrentMap { get; private set; } = "";
    public string CurrentMode { get; private set; } = "";
    public bool IsWatching => _cts is { IsCancellationRequested: false };
    public string WatchingPath => _logsRoot;

    public event Action<RaidEvent>? RaidEventDetected;
    public event Action<QuestLogEvent, string>? QuestEventDetected;
    public event Action<string>? ModeDetected;
    public event Action<string>? StatusChanged;

    public void Start(string logsRoot)
    {
        Stop();
        _logsRoot = logsRoot ?? "";
        lock (_offsetLock)
        {
            _fileOffsets.Clear();
        }

        if (string.IsNullOrWhiteSpace(_logsRoot) || !Directory.Exists(_logsRoot))
        {
            StatusChanged?.Invoke("Папка логов EFT не найдена");
            return;
        }

        var cts = new CancellationTokenSource();
        var token = cts.Token;
        lock (_stateLock)
        {
            _cts = cts;
        }
        StatusChanged?.Invoke($"Слежение за логами: {_logsRoot}");

        var task = Task.Run(async () =>
        {
            // Initialize offsets to EOF for existing files in newest session so live tail doesn't replay old spam
            var initialDir = GetLatestLogDir();
            if (initialDir != null)
            {
                try
                {
                    foreach (var f in Directory.EnumerateFiles(initialDir, "*.log"))
                    {
                        try
                        {
                            var len = new FileInfo(f).Length;
                            lock (_offsetLock) { _fileOffsets[f] = len; }
                        }
                        catch { }
                    }
                }
                catch { }
            }

            try
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        PollLatestLogs();
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"LogWatcher poll error: {ex.Message}");
                    }
                    await Task.Delay(1200, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                cts.Dispose();
            }
        });

        lock (_stateLock)
        {
            _pollTask = task;
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        Task? pollTask;
        lock (_stateLock)
        {
            cts = _cts;
            pollTask = _pollTask;
            _cts = null;
            _pollTask = null;
        }

        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            if (pollTask != null && !pollTask.IsCompleted)
            {
                try { pollTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
            }
        }
    }

    private string? GetLatestLogDir()
    {
        try
        {
            if (!Directory.Exists(_logsRoot)) return null;
            var dirs = Directory.GetDirectories(_logsRoot, "log_*")
                .OrderByDescending(d => Directory.GetLastWriteTimeUtc(d))
                .ToList();
            if (dirs.Count > 0) return dirs[0];
            // Fallback: maybe user picked a specific log_* folder directly
            if (Directory.EnumerateFiles(_logsRoot, "*.log").Any())
                return _logsRoot;
        }
        catch { }
        return null;
    }

    private static bool IsSupportedLogFile(string fname) =>
        fname.Contains("application", StringComparison.OrdinalIgnoreCase) ||
        fname.Contains("notifications", StringComparison.OrdinalIgnoreCase) ||
        fname.Contains("backend", StringComparison.OrdinalIgnoreCase) ||
        fname.Contains("output", StringComparison.OrdinalIgnoreCase);

    private void PollLatestLogs()
    {
        var dir = GetLatestLogDir();
        if (dir == null) return;

        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(dir, "*.log").ToList(); }
        catch { return; }

        foreach (var file in files)
        {
            var fname = Path.GetFileName(file);
            if (!IsSupportedLogFile(fname))
                continue;

            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                long offset;
                lock (_offsetLock)
                {
                    if (!_fileOffsets.TryGetValue(file, out offset))
                        offset = 0;
                }

                if (fs.Length < offset) offset = 0; // truncated
                if (fs.Length == offset) continue;

                var toRead = fs.Length - offset;
                if (toRead > 4 * 1024 * 1024)
                {
                    // Avoid loading a huge sudden spike into memory; read the latest 4 MB window starting after newline
                    offset = fs.Length - 4 * 1024 * 1024;
                    toRead = 4 * 1024 * 1024;
                }

                fs.Seek(offset, SeekOrigin.Begin);
                var buf = new byte[toRead];
                int totalRead = 0;
                while (totalRead < buf.Length)
                {
                    int read = fs.Read(buf, totalRead, buf.Length - totalRead);
                    if (read == 0) break;
                    totalRead += read;
                }
                if (totalRead == 0) continue;

                // Only consume up to the last '\n' so partial lines/JSON/UTF-8 sequences are not torn
                int lastNl = Array.LastIndexOf(buf, (byte)'\n', totalRead - 1);
                if (lastNl < 0) continue;

                int consumeLen = lastNl + 1;
                lock (_offsetLock)
                {
                    _fileOffsets[file] = offset + consumeLen;
                }

                var chunk = Encoding.UTF8.GetString(buf, 0, consumeLen);
                ProcessChunk(chunk, live: true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"LogWatcher file read error ({fname}): {ex.Message}");
            }
        }
    }

    public List<QuestLogEvent> ScanPastLogs(out string summary, int maxFolders = 60)
    {
        var items = ScanPastLogsWithMode(out summary, out _, maxFolders);
        var now = DateTime.Now;
        return items.Select(x => new QuestLogEvent(x.taskId, x.status, now)).ToList();
    }

    public List<(string taskId, string status, string mode)> ScanPastLogsWithMode(
        out string summary, out string lastMode, int maxFolders = 60, string fallbackMode = "")
    {
        var results = new List<(string taskId, string status, string mode)>();
        var seen = new HashSet<(string taskId, string status, string mode)>();
        lastMode = "";
        summary = "Папка логов EFT не найдена";
        if (string.IsNullOrWhiteSpace(_logsRoot) || !Directory.Exists(_logsRoot))
            return results;

        var dirs = new List<string>();
        try
        {
            dirs = Directory.GetDirectories(_logsRoot, "log_*")
                .OrderBy(d => Directory.GetLastWriteTimeUtc(d))
                .TakeLast(maxFolders)
                .ToList();
            if (dirs.Count == 0 && Directory.EnumerateFiles(_logsRoot, "*.log").Any())
                dirs.Add(_logsRoot);
        }
        catch (Exception ex)
        {
            summary = $"Ошибка чтения логов: {ex.Message}";
            return results;
        }

        int filesScanned = 0;
        var lastMapFound = "";
        var rollingMode = !string.IsNullOrEmpty(CurrentMode)
            ? CurrentMode
            : (!string.IsNullOrEmpty(fallbackMode) ? fallbackMode : "regular");

        foreach (var dir in dirs)
        {
            List<string> files;
            try
            {
                files = Directory.EnumerateFiles(dir, "*.log")
                    .Where(f => IsSupportedLogFile(Path.GetFileName(f)))
                    .OrderBy(f => f)
                    .ToList();
            }
            catch { continue; }

            var sessionTexts = new List<string>();
            var sessionMode = "";

            foreach (var file in files)
            {
                try
                {
                    using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var sr = new StreamReader(fs, Encoding.UTF8, true);
                    var text = sr.ReadToEnd();
                    filesScanned++;
                    sessionTexts.Add(text);

                    var map = ExtractLastMap(text);
                    if (!string.IsNullOrEmpty(map)) lastMapFound = map;
                    var mode = ExtractLastMode(text);
                    if (!string.IsNullOrEmpty(mode)) sessionMode = mode;
                }
                catch { }
            }

            if (!string.IsNullOrEmpty(sessionMode))
            {
                rollingMode = sessionMode;
                lastMode = sessionMode;
            }
            var effectiveMode = !string.IsNullOrEmpty(sessionMode) ? sessionMode : rollingMode;

            foreach (var text in sessionTexts)
            {
                foreach (var ev in ExtractQuestEvents(text))
                {
                    var key = (ev.TaskId, ev.Status, effectiveMode);
                    if (seen.Add(key))
                        results.Add(key);
                }
            }
        }

        if (!string.IsNullOrEmpty(lastMapFound))
            CurrentMap = lastMapFound;
        if (!string.IsNullOrEmpty(lastMode))
            CurrentMode = lastMode;

        summary = filesScanned == 0
            ? $"В папке логов ({dirs.Count} сессий) не найдены application/notifications логи"
            : $"Просканировано файлов: {filesScanned} ({dirs.Count} сессий), событий квестов: {results.Count}";
        return results;
    }

    private void ProcessChunk(string chunk, bool live)
    {
        if (string.IsNullOrEmpty(chunk)) return;

        var modeFound = ExtractLastMode(chunk);
        if (!string.IsNullOrEmpty(modeFound) && !string.Equals(CurrentMode, modeFound, StringComparison.OrdinalIgnoreCase))
        {
            CurrentMode = modeFound;
            if (live) ModeDetected?.Invoke(modeFound);
        }

        var evMode = string.IsNullOrEmpty(CurrentMode) ? "" : CurrentMode;
        foreach (var ev in ExtractQuestEvents(chunk))
        {
            if (live) QuestEventDetected?.Invoke(ev, evMode);
        }

        var lines = chunk.Split('\n');
        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimEnd('\r');
            if (line.Length == 0) continue;

            var lineTs = ParseLineTimestamp(line);
            try
            {
                if (RaidEndRegex.IsMatch(line))
                {
                    if (live && !string.IsNullOrEmpty(CurrentMap))
                        RaidEventDetected?.Invoke(new RaidEvent(CurrentMap, CurrentMap, true, lineTs));
                    continue;
                }

                var m = SceneLoadingRegex.Match(line);
                if (!m.Success) m = LocationRegex.Match(line);
                if (m.Success)
                {
                    var raw = m.Groups[1].Value;
                    if (MapAliases.TryGetValue(raw, out var norm))
                    {
                        if (!string.Equals(CurrentMap, norm, StringComparison.OrdinalIgnoreCase))
                        {
                            CurrentMap = norm;
                            if (live)
                                RaidEventDetected?.Invoke(new RaidEvent(norm, raw, false, lineTs));
                        }
                    }
                }
            }
            catch (RegexMatchTimeoutException) { }
        }
    }

    private static DateTime ParseLineTimestamp(string line)
    {
        try
        {
            var m = LineTimestampRegex.Match(line);
            if (m.Success && DateTime.TryParse(
                    m.Groups[1].Value,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeLocal,
                    out var dt))
            {
                return dt;
            }
        }
        catch { }
        return DateTime.Now;
    }

    private static string ExtractLastMap(string text)
    {
        try
        {
            var matches = LocationRegex.Matches(text);
            if (matches.Count > 0)
            {
                var raw = matches[^1].Groups[1].Value;
                if (MapAliases.TryGetValue(raw, out var norm)) return norm;
            }
        }
        catch (RegexMatchTimeoutException) { }
        return "";
    }

    private static string ExtractLastMode(string text)
    {
        try
        {
            var matches = BackendModeRegex.Matches(text);
            if (matches.Count > 0)
            {
                var raw = matches[^1].Groups[1].Value.ToLowerInvariant();
                return raw switch
                {
                    "pvp-season" => "pvp-season",
                    "pve" => "pve",
                    _ => "regular"
                };
            }
        }
        catch (RegexMatchTimeoutException) { }
        return "";
    }

    private static List<QuestLogEvent> ExtractQuestEvents(string text)
    {
        var list = new List<QuestLogEvent>();
        var seen = new HashSet<(string taskId, string status)>();
        var fallbackNow = DateTime.Now;

        void AddEvent(string id, string status, DateTime ts)
        {
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(status)) return;
            if (seen.Add((id, status)))
                list.Add(new QuestLogEvent(id, status, ts));
        }

        // Parse line-by-line where possible to capture accurate per-line timestamps and bound regex cost
        var lines = text.Split('\n');
        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimEnd('\r');
            if (line.Length < 24) continue;
            var ts = ParseLineTimestamp(line);
            if (ts == default) ts = fallbackNow;

            try
            {
                if (line.Contains("MessageText", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (Match m in QuestTemplateRegex.Matches(line))
                    {
                        var id = m.Groups[1].Value.ToLowerInvariant();
                        var kind = m.Groups[2].Value.ToLowerInvariant();
                        var status = kind switch
                        {
                            "startedmessagetext" => "started",
                            "completemessagetext" or "successmessagetext" => "complete",
                            "failmessagetext" => "failed",
                            _ => ""
                        };
                        AddEvent(id, status, ts);
                    }
                }

                if (line.Contains("templateId", StringComparison.OrdinalIgnoreCase) &&
                    line.Contains("\"type\"", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (Match m in NotificationTypeRegex.Matches(line))
                    {
                        var code = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[4].Value;
                        var id = (m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value).ToLowerInvariant();
                        var status = code switch
                        {
                            "10" => "started",
                            "11" => "failed",
                            "12" => "complete",
                            _ => ""
                        };
                        AddEvent(id, status, ts);
                    }
                }

                if ((line.Contains("questId", StringComparison.OrdinalIgnoreCase) ||
                     line.Contains("taskId", StringComparison.OrdinalIgnoreCase)) &&
                    line.Contains("status", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (Match m in QuestExplicitRegex.Matches(line))
                    {
                        var id = m.Groups[1].Value.ToLowerInvariant();
                        var rawStatus = m.Groups[2].Value.ToLowerInvariant();
                        var status = rawStatus switch
                        {
                            "started" => "started",
                            "complete" or "completed" or "success" => "complete",
                            "fail" or "failed" => "failed",
                            _ => ""
                        };
                        AddEvent(id, status, ts);
                    }
                }
            }
            catch (RegexMatchTimeoutException) { }
        }

        return list;
    }

    public void Dispose() => Stop();
}
