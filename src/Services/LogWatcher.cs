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
        ["icebreaker"] = "icebreaker",
        ["endoftheline"] = "end-of-the-line",
        ["end_of_line"] = "end-of-the-line",
        ["end-of-the-line"] = "end-of-the-line"
    };

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);

    // EFT application.log map matching lines
    private static readonly Regex LocationRegex = new(
        @"(?:Location|location|shortId|sceneName)""?\s*[:=]\s*""?(bigmap|factory4_day|factory4_night|Woods|Shoreline|Interchange|RezervBase|Lighthouse|TarkovStreets|laboratory|Sandbox_high|Sandbox_start|Sandbox|Labyrinth|Terminal|Icebreaker|EndOfTheLine|end_of_line|end-of-the-line)""?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex SceneLoadingRegex = new(
        @"(?:Loading map|LoadScene|PrepareGame|GameStarted).*?(bigmap|factory4_day|factory4_night|Woods|Shoreline|Interchange|RezervBase|Lighthouse|TarkovStreets|laboratory|Sandbox_high|Sandbox_start|Sandbox|Labyrinth|Terminal|Icebreaker|EndOfTheLine|end_of_line|end-of-the-line)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    // EFT notification / quest templateId patterns (24-hex ObjectId)
    private static readonly Regex QuestTemplateRegex = new(
        @"([0-9a-f]{24})\s+(startedMessageText|completeMessageText|successMessageText|failMessageText)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex QuestExplicitRegex = new(
        @"(?:QuestId|questId|taskId)""?\s*[:=]\s*""?([0-9a-f]{24})""?.*?(?:Status|status)""?\s*[:=]\s*""?(Started|Complete|Completed|Success|Failed|Fail)""?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex RaidStartRegex = new(
        @"GameStarted|LocalGameWorld\.Init|NetworkGameSession\.Init|Loading map|LoadScene",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex RaidEndRegex = new(
        @"GameEnded|exitStatus|LocalGameWorld\.Dispose|NetworkGameSession\.Dispose|LeaveGame",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex BackendModeRegex = new(
        @"(?:gw-(pvp-season|pve|pvp)\.escapefromtarkov|[?&]vhost=(pvp-season|pve|pvp)(?![a-z0-9-]))",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    // Pretty-printed multiline & single-line EFT notification blocks (bounded [^{}] avoids backtracking hazards)
    private static readonly Regex MessageNotificationRegex = new(
        @"""message""\s*:\s*\{[^{}]{0,600}?""type""\s*:\s*(10|11|12)\b[^{}]{0,600}?""templateId""\s*:\s*""([0-9a-f]{24})(?:\s+[^""]*)?""",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex MessageNotificationRevRegex = new(
        @"""message""\s*:\s*\{[^{}]{0,600}?""templateId""\s*:\s*""([0-9a-f]{24})(?:\s+[^""]*)?""[^{}]{0,600}?""type""\s*:\s*(10|11|12)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    // Fallback for flat single-line JSON notification objects without "message": wrapper
    private static readonly Regex NotificationTypeRegex = new(
        @"\{[^{}]{0,600}?""type""\s*:\s*(10|11|12)\b[^{}]{0,600}?""templateId""\s*:\s*""([0-9a-f]{24})(?:\s+[^""]*)?""|\{[^{}]{0,600}?""templateId""\s*:\s*""([0-9a-f]{24})(?:\s+[^""]*)?""[^{}]{0,600}?""type""\s*:\s*(10|11|12)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex NicknameLevelRegex = new(
        @"""Nickname""\s*:\s*""([^""]{1,40})""[^{}]{0,160}""Level""\s*:\s*(\d{1,2})\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex LineTimestampRegex = new(
        @"^(\d{4}-\d{2}-\d{2}\s+\d{2}:\d{2}:\d{2}(?:\.\d+)?)",
        RegexOptions.Compiled, RegexTimeout);

    private CancellationTokenSource? _cts;
    private Task? _pollTask;
    private readonly object _offsetLock = new();
    private readonly object _stateLock = new();
    private volatile string _logsRoot = "";
    private Func<string>? _logsRootResolver;
    private bool _logsRootAttachedFired;
    private DateTime _lastAutoSwitchCheckUtc = DateTime.MinValue;
    private readonly Dictionary<string, long> _fileOffsets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _fileCarryOver = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<(string file, string id, string status)> _seenLiveEvents = new();
    private readonly Dictionary<string, int> _detectedLevels = new(StringComparer.OrdinalIgnoreCase);
    private string _activeLogDir = "";
    private volatile bool _isInRaid;

    public string CurrentMap { get; private set; } = "";
    public string CurrentMode { get; private set; } = "";
    public bool IsInRaid { get => _isInRaid; private set => _isInRaid = value; }
    public bool IsWatching => _cts is { IsCancellationRequested: false };
    public string WatchingPath => _logsRoot;

    public event Action<RaidEvent>? RaidEventDetected;
    public event Action<QuestLogEvent, string>? QuestEventDetected;
    public event Action<string>? ModeDetected;
    public event Action<string, int>? PlayerLevelDetected;
    public event Action<string>? StatusChanged;
    public event Action<string>? SessionChanged;
    public event Action<string>? LogsRootAttached;

    public int? GetDetectedLevel(string? nickname)
    {
        if (string.IsNullOrWhiteSpace(nickname)) return null;
        lock (_stateLock)
        {
            return _detectedLevels.TryGetValue(nickname.Trim(), out var lvl) ? lvl : null;
        }
    }

    public void Start(string logsRoot, Func<string>? logsRootResolver = null)
    {
        Stop();
        _logsRoot = logsRoot ?? "";
        _logsRootResolver = logsRootResolver;
        _logsRootAttachedFired = false;
        _lastAutoSwitchCheckUtc = DateTime.UtcNow;
        _activeLogDir = "";
        CurrentMap = "";
        CurrentMode = "";
        IsInRaid = false;
        lock (_offsetLock)
        {
            _fileOffsets.Clear();
            _fileCarryOver.Clear();
            _seenLiveEvents.Clear();
        }
        lock (_stateLock)
        {
            _detectedLevels.Clear();
        }

        var hasRootOnStart = !string.IsNullOrWhiteSpace(_logsRoot) && Directory.Exists(_logsRoot);
        if (hasRootOnStart)
        {
            _logsRootAttachedFired = true;
            StatusChanged?.Invoke($"Слежение за логами: {_logsRoot}");
        }
        else
        {
            StatusChanged?.Invoke("Ожидание папки логов EFT...");
        }

        var cts = new CancellationTokenSource();
        var token = cts.Token;
        lock (_stateLock)
        {
            _cts = cts;
        }

        var task = Task.Run(async () =>
        {
            if (hasRootOnStart)
            {
                // Initialize offsets to EOF for existing files in newest session so live tail doesn't replay old spam
                var initialDir = GetLatestLogDir();
                if (initialDir != null)
                {
                    _activeLogDir = initialDir;
                    SeedOffsetsToEnd(initialDir);
                    RestoreInitialStateFromTail(initialDir);
                }
            }

            try
            {
                while (!token.IsCancellationRequested)
                {
                    int delayMs = 1200;
                    try
                    {
                        var curRoot = _logsRoot;
                        if (string.IsNullOrWhiteSpace(curRoot) || !Directory.Exists(curRoot))
                        {
                            _logsRootAttachedFired = false;
                            string resolved = "";
                            try { resolved = _logsRootResolver?.Invoke() ?? ""; }
                            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"LogWatcher resolver error: {ex.Message}"); }

                            if (string.IsNullOrWhiteSpace(resolved) || !Directory.Exists(resolved))
                            {
                                if (!string.IsNullOrWhiteSpace(curRoot) && Directory.Exists(curRoot))
                                    resolved = curRoot;
                            }

                            if (!string.IsNullOrWhiteSpace(resolved) && Directory.Exists(resolved))
                            {
                                SwitchRootLockedState(resolved);
                                _logsRootAttachedFired = true;
                                StatusChanged?.Invoke($"Слежение за логами: {resolved}");
                                LogsRootAttached?.Invoke(resolved);
                                PollLatestLogs();
                            }
                            else
                            {
                                delayMs = 3000;
                            }
                        }
                        else
                        {
                            if (!_logsRootAttachedFired)
                            {
                                _logsRootAttachedFired = true;
                                StatusChanged?.Invoke($"Слежение за логами: {curRoot}");
                                LogsRootAttached?.Invoke(curRoot);
                            }

                            if (!IsInRaid && (DateTime.UtcNow - _lastAutoSwitchCheckUtc) >= TimeSpan.FromSeconds(10))
                            {
                                _lastAutoSwitchCheckUtc = DateTime.UtcNow;
                                TryAutoSwitchToNewerInstall(curRoot);
                            }

                            PollLatestLogs();
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"LogWatcher poll error: {ex.Message}");
                    }
                    await Task.Delay(delayMs, token).ConfigureAwait(false);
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

    private void SwitchRootLockedState(string newRoot)
    {
        var endedMap = CurrentMap;
        var wasInRaid = IsInRaid;
        _logsRoot = newRoot;
        _activeLogDir = "";
        IsInRaid = false;
        CurrentMap = "";
        lock (_offsetLock)
        {
            _fileOffsets.Clear();
            _fileCarryOver.Clear();
            _seenLiveEvents.Clear();
        }
        if (wasInRaid)
            RaidEventDetected?.Invoke(new RaidEvent(endedMap, endedMap, true, DateTime.Now));
    }

    private void TryAutoSwitchToNewerInstall(string currentRoot)
    {
        try
        {
            var detected = SettingsService.DetectLogsPath();
            if (string.IsNullOrWhiteSpace(detected) || !Directory.Exists(detected))
                return;
            if (SettingsService.PathsEqual(currentRoot, detected))
                return;

            var curInfo = SettingsService.InspectLogsDirectory(currentRoot);
            var isStandard = SettingsService.IsStandardLogsPath(currentRoot);
            if (curInfo != null && !isStandard)
                return;

            var candInfo = SettingsService.InspectLogsDirectory(detected);
            if (curInfo == null || (candInfo != null && (candInfo.LastWriteUtc - curInfo.LastWriteUtc) >= TimeSpan.FromMinutes(10)))
            {
                SwitchRootLockedState(detected);
                _logsRootAttachedFired = true;
                StatusChanged?.Invoke($"Логи EFT переключены на свежую установку: {detected}");
                LogsRootAttached?.Invoke(detected);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"LogWatcher auto-switch check failed: {ex.Message}");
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

    private static DateTime GetLogDirSortKey(string dir)
    {
        SettingsService.TryParseLogFolderMeta(dir, out var tsUtc, out _, out _);
        return tsUtc;
    }

    private string? GetLatestLogDir()
    {
        var root = _logsRoot;
        try
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return null;
            var dirs = Directory.GetDirectories(root, "log_*")
                .OrderByDescending(GetLogDirSortKey)
                .ThenByDescending(d =>
                {
                    try { return Directory.GetLastWriteTimeUtc(d); }
                    catch { return DateTime.MinValue; }
                })
                .ToList();
            if (dirs.Count > 0) return dirs[0];
            // Fallback: maybe user picked a specific log_* folder directly
            if (Directory.EnumerateFiles(root, "*.log").Any())
                return root;
        }
        catch { }
        return null;
    }

    private static bool IsSupportedLogFile(string fname) =>
        fname.Contains("application", StringComparison.OrdinalIgnoreCase) ||
        fname.Contains("notifications", StringComparison.OrdinalIgnoreCase) ||
        fname.Contains("backend", StringComparison.OrdinalIgnoreCase) ||
        fname.Contains("output", StringComparison.OrdinalIgnoreCase);

    private static bool IsNonRaidSceneLine(string line) =>
        line.Contains("hideout", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("bunker", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("menu", StringComparison.OrdinalIgnoreCase);

    private static string ReadFileTail(string filePath, int maxBytes = 65536)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length == 0) return "";
        long start = Math.Max(0, fs.Length - maxBytes);
        fs.Seek(start, SeekOrigin.Begin);
        var buf = new byte[fs.Length - start];
        int totalRead = 0;
        while (totalRead < buf.Length)
        {
            int read = fs.Read(buf, totalRead, buf.Length - totalRead);
            if (read == 0) break;
            totalRead += read;
        }
        if (totalRead == 0) return "";
        int offset = 0;
        if (start > 0)
        {
            int firstNl = Array.IndexOf(buf, (byte)'\n', 0, totalRead);
            if (firstNl >= 0 && firstNl + 1 < totalRead)
                offset = firstNl + 1;
        }
        return Encoding.UTF8.GetString(buf, offset, totalRead - offset);
    }

    private static bool IsEftRunning()
    {
        try
        {
            var procs = System.Diagnostics.Process.GetProcessesByName("EscapeFromTarkov");
            bool any = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            return any;
        }
        catch
        {
            return false;
        }
    }

    private void RestoreInitialStateFromTail(string initialDir)
    {
        try
        {
            var appLog = Directory.EnumerateFiles(initialDir, "*application*.log")
                .OrderByDescending(f =>
                {
                    try { return File.GetLastWriteTimeUtc(f); }
                    catch { return DateTime.MinValue; }
                })
                .FirstOrDefault();

            if (appLog != null)
            {
                var logAge = DateTime.UtcNow - File.GetLastWriteTimeUtc(appLog);
                bool eftActive = IsEftRunning() && logAge < TimeSpan.FromMinutes(90);
                if (!eftActive)
                {
                    IsInRaid = false;
                }
                else
                {
                    var tail = ReadFileTail(appLog, 65536);
                    if (!string.IsNullOrEmpty(tail))
                    {
                        bool inRaid = false;
                        var lastMap = "";
                        foreach (var rawLine in tail.Split('\n'))
                        {
                            var line = rawLine.TrimEnd('\r');
                            if (line.Length == 0) continue;
                            try
                            {
                                if (RaidEndRegex.IsMatch(line))
                                {
                                    inRaid = false;
                                    lastMap = "";
                                    continue;
                                }
                                if (RaidStartRegex.IsMatch(line) && !IsNonRaidSceneLine(line))
                                {
                                    inRaid = true;
                                }
                                var m = SceneLoadingRegex.Match(line);
                                if (m.Success && !IsNonRaidSceneLine(line) && MapAliases.TryGetValue(m.Groups[1].Value, out var norm))
                                {
                                    lastMap = norm;
                                }
                            }
                            catch (RegexMatchTimeoutException) { }
                        }
                        IsInRaid = inRaid;
                        if (inRaid && !string.IsNullOrEmpty(lastMap))
                            CurrentMap = lastMap;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"LogWatcher initial app tail failed: {ex.Message}");
        }

        try
        {
            var backendLog = Directory.EnumerateFiles(initialDir, "*backend*.log")
                .OrderByDescending(f =>
                {
                    try { return File.GetLastWriteTimeUtc(f); }
                    catch { return DateTime.MinValue; }
                })
                .FirstOrDefault();

            if (backendLog != null)
            {
                var tail = ReadFileTail(backendLog, 65536);
                var mode = ExtractLastMode(tail);
                if (!string.IsNullOrEmpty(mode))
                    CurrentMode = mode;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"LogWatcher initial backend tail failed: {ex.Message}");
        }
    }

    private void SeedOffsetsToEnd(string dir)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*.log"))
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

    private void PollLatestLogs()
    {
        if (IsInRaid && !IsEftRunning())
        {
            var endedMap = CurrentMap;
            IsInRaid = false;
            CurrentMap = "";
            RaidEventDetected?.Invoke(new RaidEvent(endedMap, endedMap, true, DateTime.Now));
        }

        var dir = GetLatestLogDir();
        if (dir == null) return;

        if (string.IsNullOrEmpty(_activeLogDir))
        {
            _activeLogDir = dir;
            SeedOffsetsToEnd(dir);
            RestoreInitialStateFromTail(dir);
            SessionChanged?.Invoke(dir);
            return;
        }
        else if (!SettingsService.PathsEqual(_activeLogDir, dir))
        {
            var endedMap = CurrentMap;
            var wasInRaid = IsInRaid;
            _activeLogDir = dir;
            IsInRaid = false;
            CurrentMap = "";
            lock (_offsetLock)
            {
                _fileOffsets.Clear();
                _fileCarryOver.Clear();
                _seenLiveEvents.Clear();
            }
            if (!IsEftRunning())
                SeedOffsetsToEnd(dir);
            if (wasInRaid)
                RaidEventDetected?.Invoke(new RaidEvent(endedMap, endedMap, true, DateTime.Now));
            SessionChanged?.Invoke(dir);
        }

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
                string processPart = chunk;

                if (fname.Contains("notifications", StringComparison.OrdinalIgnoreCase))
                {
                    string carry;
                    lock (_offsetLock)
                    {
                        _fileCarryOver.TryGetValue(file, out carry!);
                    }
                    var combined = string.IsNullOrEmpty(carry) ? chunk : carry + chunk;
                    SplitIncompleteNotificationTail(combined, out processPart, out var newCarry);
                    lock (_offsetLock)
                    {
                        if (string.IsNullOrEmpty(newCarry))
                            _fileCarryOver.Remove(file);
                        else
                            _fileCarryOver[file] = newCarry.Length > 4096 ? newCarry[^4096..] : newCarry;
                    }
                }

                if (!string.IsNullOrEmpty(processPart))
                    ProcessChunk(processPart, live: true, sourceFile: file);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"LogWatcher file read error ({fname}): {ex.Message}");
            }
        }
    }

    private static void SplitIncompleteNotificationTail(string text, out string ready, out string carry)
    {
        ready = text;
        carry = "";
        if (string.IsNullOrEmpty(text)) return;

        int lastMsg = text.LastIndexOf("\"message\"", StringComparison.OrdinalIgnoreCase);
        int lastGot = text.LastIndexOf("Got notification", StringComparison.OrdinalIgnoreCase);

        int cutCandidate = -1;
        if (lastGot >= 0 && lastGot > lastMsg)
        {
            cutCandidate = lastGot;
        }
        else if (lastMsg >= 0)
        {
            // Find opening '{' for this "message": { object
            int braceOpen = text.IndexOf('{', lastMsg + 9);
            if (braceOpen < 0 || braceOpen - lastMsg > 32)
            {
                cutCandidate = lastMsg;
            }
            else
            {
                int depth = 0;
                bool inStr = false;
                bool esc = false;
                for (int i = braceOpen; i < text.Length; i++)
                {
                    char c = text[i];
                    if (esc) { esc = false; continue; }
                    if (c == '\\' && inStr) { esc = true; continue; }
                    if (c == '"') { inStr = !inStr; continue; }
                    if (inStr) continue;
                    if (c == '{') depth++;
                    else if (c == '}')
                    {
                        depth--;
                        if (depth == 0) break;
                    }
                }
                if (depth != 0)
                    cutCandidate = lastMsg;
            }
        }

        if (cutCandidate < 0) return;

        // Extend back to start of line so timestamp stays attached to the carried-over block
        int lineStart = text.LastIndexOf('\n', Math.Max(0, cutCandidate - 1));
        int cutIdx = lineStart >= 0 ? lineStart + 1 : cutCandidate;
        int tailLen = text.Length - cutIdx;

        // Cap carry-over to 4 KB per file so we never get stuck on huge/malformed blocks
        if (tailLen <= 0 || tailLen > 4096) return;

        ready = text[..cutIdx];
        carry = text[cutIdx..];
    }

    public List<QuestLogEvent> ScanPastLogs(out string summary, int maxFolders = 60)
    {
        var items = ScanPastLogsWithMode(out summary, out _, maxFolders);
        var now = DateTime.Now;
        return items.Select(x => new QuestLogEvent(x.taskId, x.status, now)).ToList();
    }

    public List<(string taskId, string status, string mode)> ScanLatestSessionWithMode(
        out string summary, out string lastMode, string fallbackMode = "")
        => ScanPastLogsWithMode(out summary, out lastMode, maxFolders: 1, fallbackMode: fallbackMode);

    public List<(string taskId, string status, string mode)> ScanPastLogsWithMode(
        out string summary, out string lastMode, int maxFolders = 60, string fallbackMode = "", TimeSpan? maxAge = null)
    {
        var results = new List<(string taskId, string status, string mode)>();
        var seen = new HashSet<(string taskId, string status, string mode)>();
        lastMode = "";
        summary = "Папка логов EFT не найдена";
        var root = _logsRoot;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            return results;

        var effectiveMaxAge = maxAge ?? (maxFolders <= 2 ? TimeSpan.FromHours(24) : (TimeSpan?)null);
        var cutoffUtc = effectiveMaxAge.HasValue ? DateTime.UtcNow - effectiveMaxAge.Value : DateTime.MinValue;

        var dirs = new List<string>();
        try
        {
            dirs = Directory.GetDirectories(root, "log_*")
                .Where(d =>
                {
                    if (!effectiveMaxAge.HasValue) return true;
                    try { return Directory.GetLastWriteTimeUtc(d) >= cutoffUtc; }
                    catch { return false; }
                })
                .OrderBy(GetLogDirSortKey)
                .ThenBy(d =>
                {
                    try { return Directory.GetLastWriteTimeUtc(d); }
                    catch { return DateTime.MinValue; }
                })
                .TakeLast(maxFolders)
                .ToList();
            if (dirs.Count == 0 && Directory.EnumerateFiles(root, "*.log").Any())
            {
                if (!effectiveMaxAge.HasValue)
                    dirs.Add(root);
                else if (Directory.EnumerateFiles(root, "*.log").Any(f =>
                {
                    try { return File.GetLastWriteTimeUtc(f) >= cutoffUtc; }
                    catch { return false; }
                }))
                    dirs.Add(root);
            }
        }
        catch (Exception ex)
        {
            summary = $"Ошибка чтения логов: {ex.Message}";
            return results;
        }

        if (dirs.Count == 0)
        {
            summary = "Свежих сессий логов EFT за последние 24 часа не найдено";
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

                    foreach (var (nick, lvl) in ExtractNicknameLevels(text))
                    {
                        lock (_stateLock) { _detectedLevels[nick] = lvl; }
                    }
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

        int activeCount = results.Count(r => r.status == "started");
        int completedCount = results.Count(r => r.status == "complete");
        int failedCount = results.Count(r => r.status == "failed");

        summary = filesScanned == 0
            ? $"В папке логов ({dirs.Count} сессий) не найдены application/notifications логи"
            : $"Просканировано файлов: {filesScanned} ({dirs.Count} сессий), событий квестов: {results.Count} (взято: {activeCount}, выполнено: {completedCount}, провалено: {failedCount})";
        return results;
    }

    private void ProcessChunk(string chunk, bool live, string sourceFile = "")
    {
        if (string.IsNullOrEmpty(chunk)) return;

        var modeFound = ExtractLastMode(chunk);
        if (!string.IsNullOrEmpty(modeFound) && !string.Equals(CurrentMode, modeFound, StringComparison.OrdinalIgnoreCase))
        {
            CurrentMode = modeFound;
            if (live) ModeDetected?.Invoke(modeFound);
        }

        foreach (var (nick, lvl) in ExtractNicknameLevels(chunk))
        {
            bool changed;
            lock (_stateLock)
            {
                changed = !_detectedLevels.TryGetValue(nick, out var prev) || prev != lvl;
                _detectedLevels[nick] = lvl;
            }
            if (live && changed)
                PlayerLevelDetected?.Invoke(nick, lvl);
        }

        var evMode = string.IsNullOrEmpty(CurrentMode) ? "" : CurrentMode;
        foreach (var ev in ExtractQuestEvents(chunk))
        {
            if (live && IsEftRunning())
            {
                bool isNew;
                lock (_offsetLock)
                {
                    if (_seenLiveEvents.Count > 4096) _seenLiveEvents.Clear();
                    isNew = _seenLiveEvents.Add((sourceFile ?? "", ev.TaskId, ev.Status));
                }
                if (isNew)
                    QuestEventDetected?.Invoke(ev, evMode);
            }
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
                    var endedMap = CurrentMap;
                    var wasInRaid = IsInRaid;
                    IsInRaid = false;
                    CurrentMap = "";
                    if (live && wasInRaid)
                        RaidEventDetected?.Invoke(new RaidEvent(endedMap, endedMap, true, lineTs));
                    continue;
                }

                if (RaidStartRegex.IsMatch(line) && !IsNonRaidSceneLine(line))
                {
                    IsInRaid = true;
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
        if (!text.Contains("gw-", StringComparison.OrdinalIgnoreCase) &&
            !text.Contains("vhost=", StringComparison.OrdinalIgnoreCase))
            return "";

        string last = "";
        var lines = text.Split('\n');
        foreach (var rawLine in lines)
        {
            if (!rawLine.Contains("gw-", StringComparison.OrdinalIgnoreCase) &&
                !rawLine.Contains("vhost=", StringComparison.OrdinalIgnoreCase))
                continue;

            // EFT 1.3.5.1 always queries gw-pvp.escapefromtarkov.ru/client/game/mode even in pvp-season/pve
            if (rawLine.Contains("/client/game/mode", StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                var matches = BackendModeRegex.Matches(rawLine);
                if (matches.Count > 0)
                {
                    var m = matches[^1];
                    var raw = (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).ToLowerInvariant();
                    last = raw switch
                    {
                        "pvp-season" => "pvp-season",
                        "pve" => "pve",
                        _ => "regular"
                    };
                }
            }
            catch (RegexMatchTimeoutException) { }
        }
        return last;
    }

    private static List<(string nickname, int level)> ExtractNicknameLevels(string text)
    {
        var list = new List<(string nickname, int level)>();
        if (!text.Contains("\"Nickname\"", StringComparison.OrdinalIgnoreCase) ||
            !text.Contains("\"Level\"", StringComparison.OrdinalIgnoreCase))
            return list;

        try
        {
            foreach (Match m in NicknameLevelRegex.Matches(text))
            {
                var nick = m.Groups[1].Value.Trim();
                if (string.IsNullOrEmpty(nick)) continue;
                if (int.TryParse(m.Groups[2].Value, System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out var lvl) && lvl is >= 1 and <= 79)
                {
                    list.Add((nick, lvl));
                }
            }
        }
        catch (RegexMatchTimeoutException) { }
        return list;
    }

    private static DateTime FindNearestPrecedingTimestamp(string text, int matchIndex, DateTime fallback)
    {
        int startLimit = Math.Max(0, matchIndex - 1500);
        int cursor = Math.Min(matchIndex, text.Length - 1);
        while (cursor >= startLimit)
        {
            int lineStart = text.LastIndexOf('\n', cursor);
            int actualStart = lineStart >= 0 ? lineStart + 1 : 0;
            int lineEnd = text.IndexOf('\n', actualStart);
            if (lineEnd < 0) lineEnd = text.Length;
            int len = Math.Min(40, Math.Max(0, lineEnd - actualStart));
            if (len >= 19)
            {
                var prefix = text.Substring(actualStart, len).TrimEnd('\r');
                var ts = ParseLineTimestamp(prefix);
                if (LineTimestampRegex.IsMatch(prefix))
                    return ts;
            }
            if (lineStart <= 0) break;
            cursor = lineStart - 1;
        }
        return fallback;
    }

    private static string MapNotificationTypeCode(string code) => code switch
    {
        "10" => "started",
        "11" => "failed",
        "12" => "complete",
        _ => ""
    };

    private static List<QuestLogEvent> ExtractQuestEvents(string text)
    {
        var positioned = new List<(int pos, QuestLogEvent ev)>();
        var seen = new HashSet<(string taskId, string status)>();
        var fallbackNow = DateTime.Now;

        void AddEvent(int pos, string id, string status, DateTime ts)
        {
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(status)) return;
            if (seen.Add((id, status)))
                positioned.Add((pos, new QuestLogEvent(id, status, ts)));
        }

        // 1) Full-text multiline pretty-printed JSON scan for EFT push-notifications ("message": { ... })
        // Note: never inspect "text" — EFT writes "text": "quest started" even for type 12 (complete)!
        if (text.Contains("templateId", StringComparison.OrdinalIgnoreCase) &&
            text.Contains("\"type\"", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                foreach (Match m in MessageNotificationRegex.Matches(text))
                {
                    var status = MapNotificationTypeCode(m.Groups[1].Value);
                    var id = m.Groups[2].Value.ToLowerInvariant();
                    var ts = FindNearestPrecedingTimestamp(text, m.Index, fallbackNow);
                    AddEvent(m.Index, id, status, ts);
                }
            }
            catch (RegexMatchTimeoutException) { }

            try
            {
                foreach (Match m in MessageNotificationRevRegex.Matches(text))
                {
                    var id = m.Groups[1].Value.ToLowerInvariant();
                    var status = MapNotificationTypeCode(m.Groups[2].Value);
                    var ts = FindNearestPrecedingTimestamp(text, m.Index, fallbackNow);
                    AddEvent(m.Index, id, status, ts);
                }
            }
            catch (RegexMatchTimeoutException) { }
        }

        // 2) Line-by-line scan for standalone MessageText keys, single-line flat notifications, and explicit questId/taskId
        int lineOffset = 0;
        var lines = text.Split('\n');
        foreach (var rawLine in lines)
        {
            int curOffset = lineOffset;
            lineOffset += rawLine.Length + 1;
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
                        AddEvent(curOffset + m.Index, id, status, ts);
                    }
                }

                if (line.Contains("templateId", StringComparison.OrdinalIgnoreCase) &&
                    line.Contains("\"type\"", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (Match m in NotificationTypeRegex.Matches(line))
                    {
                        var code = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[4].Value;
                        var id = (m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value).ToLowerInvariant();
                        var status = MapNotificationTypeCode(code);
                        AddEvent(curOffset + m.Index, id, status, ts);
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
                        AddEvent(curOffset + m.Index, id, status, ts);
                    }
                }
            }
            catch (RegexMatchTimeoutException) { }
        }

        return positioned.OrderBy(p => p.pos).Select(p => p.ev).ToList();
    }

    public void Dispose() => Stop();
}
