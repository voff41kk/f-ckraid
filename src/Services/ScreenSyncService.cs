using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RaidCommand.Services;

public sealed record ScreenSyncLastStats(
    int TasksAddedActive,
    int TasksCompleted,
    int TasksFailed,
    bool LevelChanged);

public sealed record ScreenSyncStateDto(
    bool Enabled,
    string Status,
    string Reason,
    string LastScreen,
    string LastScanUtc,
    string LastAppliedUtc,
    bool BlackFrameWarning,
    bool OcrAvailable,
    IReadOnlyList<string> OcrLanguages,
    bool IsInRaid,
    bool EftForeground,
    bool CanUndo,
    string UndoBatchId,
    string UndoSummary,
    ScreenSyncLastStats LastStats,
    IReadOnlyList<string> LastOcrLines,
    string LastSuccessUtc,
    string LastSuccessMode,
    int LastSuccessTasksCount,
    int LastSuccessLevel,
    string LastSuccessSummary);

public sealed record ScreenSyncSuggestion(
    string TaskId,
    string Name,
    string TraderId,
    int MinLvl,
    string CurrentStatus);

public sealed record ScreenSyncPreviewDto(
    string Screen,
    int? DetectedLevel,
    List<ScreenSyncSuggestion> Suggestions,
    IReadOnlyList<string> RawLines,
    string Message);

public sealed record ScreenSyncAppliedItem(
    string TaskId,
    string Name,
    string PrevStatus,
    string NewStatus);

public sealed record ScreenSyncAppliedDto(
    string BatchId,
    string Mode,
    string Screen,
    string Summary,
    int TasksAddedActive,
    int TasksCompleted,
    int TasksFailed,
    int SkippedAmbiguous,
    int LevelBefore,
    int LevelAfter,
    bool LevelChanged,
    bool CanUndo,
    List<ScreenSyncAppliedItem> Items);

public sealed record ScreenSyncManualResultDto(
    bool Ok,
    string Screen,
    string Message,
    bool BlackFrame);

public sealed record ScreenSyncUndoResultDto(
    bool Ok,
    string BatchId,
    string Mode,
    int RevertedTasks,
    bool RevertedLevel,
    int LevelAfter,
    string Summary);

internal sealed record TaskIndexEntry(
    string TaskId,
    string Name,
    string RuNorm,
    string EnFullNorm,
    string EnCleanNorm,
    string TraderId,
    int MinLvl);

internal sealed class ScreenSyncTaskIndex
{
    public List<TaskIndexEntry> AllTasks { get; init; } = new();
    public Dictionary<string, List<TaskIndexEntry>> ByRuExact { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, List<TaskIndexEntry>> ByEnExact { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> TraderAliasToId { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> TraderIdToName { get; init; } = new(StringComparer.Ordinal);
}

internal sealed record ParsedTaskMatch(
    string TaskId,
    string Name,
    string Status,
    bool ExactMatch,
    bool ExactStatus,
    double Score,
    string MatchedText);

internal sealed record TaskParseResult(
    List<ParsedTaskMatch> Matches,
    int SkippedAmbiguous);

internal sealed record ParsedTaskSuggestion(
    string TaskId,
    string Name,
    string TraderId,
    int MinLvl,
    bool ExactMatch,
    double Score,
    string MatchedText);

internal sealed record TaskParseResultV2(
    List<ParsedTaskMatch> Matches,
    List<ParsedTaskSuggestion> Suggestions,
    int SkippedAmbiguous);

public sealed class ScreenSyncService : IDisposable
{
    public const int MaxPasteImageBytes = 12 * 1024 * 1024;
    private const int MaxOcrDiagLines = 15;
    private const int MaxOcrDiagLineLength = 80;
    private const int SigWidth = 64;
    private const int SigHeight = 36;
    private const int SigLength = SigWidth * SigHeight;
    private const int MinClientWidth = 640;
    private const int MinClientHeight = 480;

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(150);

    private static readonly Regex PrestigeSuffixRegex = new(
        @"\s*\(\s*prestige\s+\d+\s*\)\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex QuestSuffixRegex = new(
        @"\s*\(\s*quest\s*\)\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex SeasonTagSuffixRegex = new(
        @"\s*[\[\(]\s*untar\s+control\s*[\]\)]\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex OverallLevelAnchorRegex = new(
        @"(?<![\d/])(?:уровень|level|lvl|ур\.?)\s*[:\-]?\s*(\d{1,2})(?![\d/])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex OverallLevelTrailingAnchorRegex = new(
        @"(?<![\d/])(\d{1,2})\s+(?:уровень|level|lvl|ур\.?)(?![a-zа-я0-9])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex OnlyDigitsRegex = new(
        @"^\s*(\d{1,2})\s*$",
        RegexOptions.Compiled, RegexTimeout);

    private static readonly Regex OnlyLevelLabelRegex = new(
        @"^\s*(?:уровень|level|lvl|ур\.?)\s*[:\-]?\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly HashSet<string> RomanTokens = new(StringComparer.Ordinal)
    {
        "i", "ii", "iii", "iv", "v", "vi", "vii", "viii", "ix", "x"
    };

    private static readonly string[] IgnoredLevelContextTokens =
    {
        "навык", "умение", "skill", "торгов", "trader", "лоял", "loyalty",
        "опыт", "exp", "репутац", "rep", "убежищ", "hideout", "престиж", "prestige",
        "scav", "дикий"
    };

    private static readonly Regex IgnoredLevelContextFuzzyRegex = new(
        @"(?:sk[il1]{2,3}|ski[l1]|loyalt|навык|h[aа]в[bbl1]+k|haвblк)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex LeadingIconGlyphRegex = new(
        @"^[оo0]\s+(.{5,})$",
        RegexOptions.Compiled, RegexTimeout);

    // Built-in RU <-> EN trader aliases (normalized lowercase, ё->е) mapped by canonical trader ID
    private static readonly (string TraderId, string[] Aliases)[] BuiltInTraderAliases =
    {
        ("54cb50c76803fa8b248b4571", new[] { "прапор", "prapor" }),
        ("54cb57776803fa99248b456e", new[] { "терапевт", "therapist" }),
        ("579dc571d53a0658a154fbec", new[] { "скупщик", "fence" }),
        ("58330581ace78e27b8b10cee", new[] { "лыжник", "skier" }),
        ("5935c25fb3acc3127c3d8cd9", new[] { "миротворец", "peacekeeper" }),
        ("5a7c2eca46aef81a7ca2145d", new[] { "механик", "mechanic" }),
        ("5ac3b934156ae10c4430e83c", new[] { "барахольщик", "ragman" }),
        ("5c0647fdd443bc2504c2d371", new[] { "егерь", "jaeger" }),
        ("638f541a29ffd1183d187f57", new[] { "смотритель", "lightkeeper" }),
        ("6617beeaa9cfa777ca915b7c", new[] { "реф", "ref" }),
        ("656f0f98d80a697f855d34b1", new[] { "водитель бтр", "btr driver", "btr-driver", "btrdriver" }),
        ("68fe15910f29ba3fdbba9d54", new[] { "таран", "taran" }),
        ("68fe15990f29ba3fdbba9d55", new[] { "радиостанция", "radio station", "radio-station" }),
        ("688246518448b05efd61d461", new[] { "мистер керман", "mr kerman", "mr-kerman" }),
        ("688246958448b05efd61d462", new[] { "воевода", "voevoda" }),
        ("69e0d6cc77b63940375b9173", new[] { "выживший", "survivor" })
    };

    private static readonly string[] IgnoredMapColumnLabels =
    {
        "любая", "any", "таможня", "customs", "лес", "woods", "берег", "shoreline",
        "развязка", "interchange", "резерв", "reserve", "завод", "factory",
        "маяк", "lighthouse", "улицы таркова", "streets of tarkov",
        "эпицентр", "ground zero", "лаборатория", "the lab", "lab", "лабиринт", "the labyrinth"
    };

    // Multi-word / priority status phrases (checked longest-first; "ready to complete" MUST precede "complete"!)
    private static readonly (string Phrase, string Status, bool Exact)[] StatusPhrases =
    {
        ("готово к сдаче", "active", true),
        ("ready to complete", "active", true),
        ("in progress", "active", true),
        ("в процессе", "active", true),
        ("заблокировано", "ignore", true),
        ("недоступно", "ignore", true),
        ("доступно", "ignore", true),
        ("available", "ignore", true),
        ("принять", "ignore", true),
        ("начать", "ignore", true),
        ("accept", "ignore", true),
        ("locked", "ignore", true),
        ("выполняется", "active", true),
        ("completed", "complete", true),
        ("выполнено", "complete", true),
        ("завершено", "complete", true),
        ("провалено", "failed", true),
        ("завершить", "active", true),
        ("выполнен", "complete", true),
        ("завершен", "complete", true),
        ("провален", "failed", true),
        ("complete", "complete", true),
        ("success", "complete", true),
        ("неудача", "failed", true),
        ("активно", "active", true),
        ("активен", "active", true),
        ("started", "active", true),
        ("active", "active", true),
        ("failed", "failed", true),
        ("сдан", "complete", true),
        ("fail", "failed", true)
    };

    private static readonly Dictionary<char, char> LatinToCyrHomoglyphs = new()
    {
        ['a'] = 'а', ['e'] = 'е', ['o'] = 'о', ['p'] = 'р',
        ['c'] = 'с', ['y'] = 'у', ['x'] = 'х', ['k'] = 'к',
        ['m'] = 'м', ['h'] = 'н', ['t'] = 'т', ['b'] = 'в'
    };

    private static readonly Dictionary<char, char> CyrToLatinHomoglyphs = new()
    {
        ['а'] = 'a', ['е'] = 'e', ['о'] = 'o', ['р'] = 'p',
        ['с'] = 'c', ['у'] = 'y', ['х'] = 'x', ['к'] = 'k',
        ['м'] = 'm', ['н'] = 'h', ['т'] = 't', ['в'] = 'b'
    };

    private sealed record UndoBatch(
        string BatchId,
        string Mode,
        string Summary,
        List<TaskStatusDelta> Deltas,
        bool LevelChanged,
        int PrevLevel,
        int NewLevel);

    private sealed record FrameSignature(
        byte[] Luma,
        double AvgLuma,
        byte MaxLuma,
        double DiffMad,
        double ChangedRatio);

    private readonly SettingsService _settings;
    private readonly ProgressStore _progress;
    private readonly LogWatcher _logWatcher;

    private readonly object _stateLock = new();
    private readonly object _indexLock = new();
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private Bitmap? _captureBmp;
    private byte[]? _prevSig;
    private int _manualScanBusy;
    private int _blackFrameStreak;
    private bool _blackFrameWarning;
    private string _status = "disabled";
    private string _reason = "Выключено в настройках";
    private string _lastScreen = "";
    private string _lastScanUtc = "";
    private string _lastAppliedUtc = "";
    private string _lastSuccessUtc = "";
    private string _lastSuccessMode = "";
    private int _lastSuccessTasksCount;
    private int _lastSuccessLevel;
    private string _lastSuccessSummary = "";
    private bool _lastEftForeground;
    private ScreenSyncLastStats _lastStats = new(0, 0, 0, false);
    private IReadOnlyList<string> _lastOcrLines = Array.Empty<string>();
    private string _lastSuggestionsKey = "";
    private ScreenSyncStateDto? _lastEmittedState;
    private UndoBatch? _undoBatch;

    private int? _pendingLevelValue;
    private DateTime _pendingLevelUntilUtc = DateTime.MinValue;
    private readonly Dictionary<(string taskId, string status), int> _pendingTaskConfirms = new();
    private readonly Dictionary<string, HashSet<string>> _suppressedByMode = new(StringComparer.OrdinalIgnoreCase);
    private string _lastTasksMode = "";

    private string _loadedMode = "";
    private DateTime _loadedTasksWriteUtc = DateTime.MinValue;
    private DateTime _loadedTradersWriteUtc = DateTime.MinValue;
    private DateTime _loadedSeasonSuppWriteUtc = DateTime.MinValue;
    private ScreenSyncTaskIndex _index = new();

    public event Action<ScreenSyncStateDto>? StateChanged;
    public event Action<ScreenSyncAppliedDto>? BatchApplied;
    public event Action<ScreenSyncManualResultDto>? ManualScanFinished;
    public event Action<ScreenSyncPreviewDto>? PreviewReady;

    public ScreenSyncService(SettingsService settings, ProgressStore progress, LogWatcher logWatcher)
    {
        _settings = settings;
        _progress = progress;
        _logWatcher = logWatcher;
        RefreshInitialStatus();
    }

    private void RefreshInitialStatus()
    {
        lock (_stateLock)
        {
            if (!ItemOcrService.IsOcrAvailable)
            {
                _status = "no_ocr";
                _reason = "Нет Windows OCR (ru/en)";
            }
            else if (!_settings.Current.AutoScreenSyncEnabled)
            {
                _status = "disabled";
                _reason = "Выключено в настройках";
            }
            else
            {
                _status = "waiting_eft";
                _reason = "Жду окно Escape from Tarkov";
            }
        }
    }

    public void Start()
    {
        lock (_stateLock)
        {
            if (_cts != null) return;
            _cts = new CancellationTokenSource();
        }
        var token = _cts.Token;
        EmitStateIfChanged(force: true);
        _loopTask = Task.Run(() => LoopAsync(token));
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        Task? loopTask;
        lock (_stateLock)
        {
            cts = _cts;
            loopTask = _loopTask;
            _cts = null;
            _loopTask = null;
        }
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            SignalWake();
            if (loopTask != null && !loopTask.IsCompleted)
            {
                try { loopTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
            }
            cts.Dispose();
        }
    }

    public void Dispose()
    {
        Stop();
        bool acquired = false;
        try
        {
            acquired = _scanGate.Wait(2500);
            if (acquired)
            {
                _captureBmp?.Dispose();
                _captureBmp = null;
            }
        }
        catch { }
        finally
        {
            if (acquired)
            {
                try { _scanGate.Release(); } catch { }
                try { _scanGate.Dispose(); } catch { }
            }
            try { _wakeSignal.Dispose(); } catch { }
        }
    }

    public void OnSettingsChanged()
    {
        if (!_settings.Current.AutoScreenSyncEnabled)
        {
            ClearPendingConfirmations();
            UpdateStatus(
                ItemOcrService.IsOcrAvailable ? "disabled" : "no_ocr",
                ItemOcrService.IsOcrAvailable ? "Выключено в настройках" : "Нет Windows OCR (ru/en)",
                eftForeground: _lastEftForeground);
        }
        SignalWake();
        EmitStateIfChanged(force: false);
    }

    public void OnModeChanged(string newMode)
    {
        lock (_stateLock)
        {
            if (!string.Equals(_lastTasksMode, newMode, StringComparison.OrdinalIgnoreCase))
            {
                _pendingTaskConfirms.Clear();
                _pendingLevelValue = null;
                _pendingLevelUntilUtc = DateTime.MinValue;
                _prevSig = null;
                _lastTasksMode = newMode;
            }
        }
        SignalWake();
    }

    public void OnManualProgressUpdated(string mode, ModeProgress prevSnap, ModeProgress nextSnap)
    {
        if (string.IsNullOrWhiteSpace(mode)) return;
        lock (_stateLock)
        {
            if (!_suppressedByMode.TryGetValue(mode, out var suppressed))
            {
                suppressed = new HashSet<string>(StringComparer.Ordinal);
                _suppressedByMode[mode] = suppressed;
            }

            static HashSet<string> AnyTracked(ModeProgress s)
            {
                var set = new HashSet<string>(s.ActiveTasks, StringComparer.Ordinal);
                foreach (var id in s.CompletedTasks) set.Add(id);
                foreach (var id in s.FailedTasks) set.Add(id);
                return set;
            }

            var prevAny = AnyTracked(prevSnap);
            var nextAny = AnyTracked(nextSnap);

            foreach (var id in prevAny)
            {
                if (!nextAny.Contains(id))
                    suppressed.Add(id);
            }
            foreach (var id in nextAny)
            {
                suppressed.Remove(id);
            }
            foreach (var id in nextSnap.DeferredTasks)
            {
                suppressed.Add(id);
            }
        }
    }

    public void Invalidate(string? mode = null)
    {
        lock (_indexLock)
        {
            if (string.IsNullOrEmpty(mode) || string.Equals(_loadedMode, mode, StringComparison.OrdinalIgnoreCase))
            {
                _loadedMode = "";
                _loadedTasksWriteUtc = DateTime.MinValue;
                _loadedTradersWriteUtc = DateTime.MinValue;
            _loadedSeasonSuppWriteUtc = DateTime.MinValue;
                _index = new ScreenSyncTaskIndex();
            }
        }
    }

    public ScreenSyncStateDto GetState()
    {
        lock (_stateLock)
        {
            return BuildStateSnapshotLocked();
        }
    }

    private ScreenSyncStateDto BuildStateSnapshotLocked()
    {
        var ocrAvail = ItemOcrService.IsOcrAvailable;
        var langs = ItemOcrService.GetAvailableLanguages();
        var canUndo = _undoBatch != null;
        return new ScreenSyncStateDto(
            Enabled: _settings.Current.AutoScreenSyncEnabled,
            Status: _status,
            Reason: _reason,
            LastScreen: _lastScreen,
            LastScanUtc: _lastScanUtc,
            LastAppliedUtc: _lastAppliedUtc,
            BlackFrameWarning: _blackFrameWarning,
            OcrAvailable: ocrAvail,
            OcrLanguages: langs,
            IsInRaid: _logWatcher.IsInRaid,
            EftForeground: _lastEftForeground,
            CanUndo: canUndo,
            UndoBatchId: _undoBatch?.BatchId ?? "",
            UndoSummary: _undoBatch?.Summary ?? "",
            LastStats: _lastStats,
            LastOcrLines: _lastOcrLines,
            LastSuccessUtc: _lastSuccessUtc,
            LastSuccessMode: _lastSuccessMode,
            LastSuccessTasksCount: _lastSuccessTasksCount,
            LastSuccessLevel: _lastSuccessLevel,
            LastSuccessSummary: _lastSuccessSummary);
    }

    private void RecordLastSuccess(string mode, int level, string summary)
    {
        var activeCount = _progress.GetMode(mode).ActiveTasks.Count;
        var nowUtc = DateTime.UtcNow.ToString("o");
        lock (_stateLock)
        {
            _lastSuccessUtc = nowUtc;
            _lastSuccessMode = mode;
            _lastSuccessTasksCount = activeCount;
            _lastSuccessLevel = level;
            _lastSuccessSummary = summary;
        }
    }

    private void UpdateStatus(string status, string reason, bool? eftForeground = null)
    {
        lock (_stateLock)
        {
            _status = status;
            _reason = reason;
            if (eftForeground.HasValue)
                _lastEftForeground = eftForeground.Value;
        }
        EmitStateIfChanged(force: false);
    }

    private void EmitStateIfChanged(bool force)
    {
        ScreenSyncStateDto snapshot;
        bool shouldEmit = false;
        lock (_stateLock)
        {
            snapshot = BuildStateSnapshotLocked();
            if (force || _lastEmittedState == null || !StatesEqual(_lastEmittedState, snapshot))
            {
                _lastEmittedState = snapshot;
                shouldEmit = true;
            }
        }
        if (shouldEmit)
        {
            StateChanged?.Invoke(snapshot);
        }
    }

    private static bool StatesEqual(ScreenSyncStateDto a, ScreenSyncStateDto b) =>
        a.Enabled == b.Enabled &&
        a.Status == b.Status &&
        a.Reason == b.Reason &&
        a.LastScreen == b.LastScreen &&
        a.LastScanUtc == b.LastScanUtc &&
        a.LastAppliedUtc == b.LastAppliedUtc &&
        a.BlackFrameWarning == b.BlackFrameWarning &&
        a.OcrAvailable == b.OcrAvailable &&
        a.IsInRaid == b.IsInRaid &&
        a.EftForeground == b.EftForeground &&
        a.CanUndo == b.CanUndo &&
        a.UndoBatchId == b.UndoBatchId &&
        a.UndoSummary == b.UndoSummary &&
        a.LastStats == b.LastStats &&
        a.LastSuccessUtc == b.LastSuccessUtc &&
        a.LastSuccessMode == b.LastSuccessMode &&
        a.LastSuccessTasksCount == b.LastSuccessTasksCount &&
        a.LastSuccessLevel == b.LastSuccessLevel &&
        a.LastSuccessSummary == b.LastSuccessSummary &&
        a.OcrLanguages.SequenceEqual(b.OcrLanguages, StringComparer.Ordinal) &&
        a.LastOcrLines.SequenceEqual(b.LastOcrLines, StringComparer.Ordinal);

    private void SetLastOcrLines(IEnumerable<string>? rawLines)
    {
        var sanitized = SanitizeOcrLines(rawLines);
        lock (_stateLock)
        {
            _lastOcrLines = sanitized;
        }
        EmitStateIfChanged(force: false);
    }

    private static IReadOnlyList<string> SanitizeOcrLines(IEnumerable<string>? rawLines)
    {
        if (rawLines == null) return Array.Empty<string>();
        var result = new List<string>(MaxOcrDiagLines);
        foreach (var raw in rawLines)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var sb = new StringBuilder(Math.Min(raw.Length, MaxOcrDiagLineLength));
            bool prevSpace = false;
            foreach (var ch in raw)
            {
                if (char.IsControl(ch) || char.IsWhiteSpace(ch))
                {
                    if (!prevSpace && sb.Length > 0)
                    {
                        sb.Append(' ');
                        prevSpace = true;
                    }
                }
                else
                {
                    sb.Append(ch);
                    prevSpace = false;
                }
                if (sb.Length >= MaxOcrDiagLineLength) break;
            }
            var clean = sb.ToString().Trim();
            if (clean.Length == 0) continue;
            result.Add(clean);
            if (result.Count >= MaxOcrDiagLines) break;
        }
        return result;
    }

    private void ClearPendingConfirmations()
    {
        lock (_stateLock)
        {
            _pendingLevelValue = null;
            _pendingLevelUntilUtc = DateTime.MinValue;
            _pendingTaskConfirms.Clear();
        }
    }

    public void WakeNow() => SignalWake();

    private void SignalWake()
    {
        try
        {
            if (_wakeSignal.CurrentCount == 0)
                _wakeSignal.Release();
        }
        catch { }
    }

    private async Task WaitOrWakeAsync(int delayMs, CancellationToken token)
    {
        try
        {
            await _wakeSignal.WaitAsync(Math.Max(50, delayMs), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    private async Task LoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            int nextDelayMs = 3000;
            try
            {
                if (!ItemOcrService.IsOcrAvailable)
                {
                    UpdateStatus("no_ocr", "Нет Windows OCR (ru/en)", eftForeground: false);
                    nextDelayMs = 3000;
                }
                else if (!_settings.Current.AutoScreenSyncEnabled)
                {
                    UpdateStatus("disabled", "Выключено в настройках", eftForeground: IsEftForegroundWindow(out _));
                    nextDelayMs = 3000;
                }
                else if (_logWatcher.IsInRaid)
                {
                    ClearPendingConfirmations();
                    UpdateStatus("paused_raid", "Пауза: вы в рейде", eftForeground: IsEftForegroundWindow(out _));
                    nextDelayMs = 3000;
                }
                else if (!IsEftForegroundWindow(out var rect, out var fullRect))
                {
                    UpdateStatus("waiting_eft", "Жду окно Escape from Tarkov", eftForeground: false);
                    nextDelayMs = 700;
                }
                else
                {
                    bool hasPendingConfirm;
                    lock (_stateLock)
                    {
                        hasPendingConfirm = _pendingLevelValue.HasValue || _pendingTaskConfirms.Count > 0;
                    }

                    var acquired = await _scanGate.WaitAsync(0, token).ConfigureAwait(false);
                    if (acquired)
                    {
                        try
                        {
                            var outcome = await ExecuteScanPassAsync(
                                rect,
                                fullRect,
                                isManual: false,
                                bypassIdenticalSkip: hasPendingConfirm,
                                token).ConfigureAwait(false);

                            nextDelayMs = outcome.CooldownMs;
                        }
                        finally
                        {
                            _scanGate.Release();
                        }
                    }
                    else
                    {
                        nextDelayMs = 1200;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ScreenSyncService loop error: {ex.Message}");
                nextDelayMs = 3000;
            }

            await WaitOrWakeAsync(nextDelayMs, token).ConfigureAwait(false);
        }
    }

    public async Task TriggerManualScanAsync(int delayMs = 3000)
    {
        if (Interlocked.CompareExchange(ref _manualScanBusy, 1, 0) != 0)
        {
            ManualScanFinished?.Invoke(new ScreenSyncManualResultDto(
                Ok: false, Screen: "", Message: "Сканирование уже выполняется", BlackFrame: false));
            return;
        }

        try
        {
            var clampedDelay = Math.Clamp(delayMs, 0, 10000);
            var token = _cts?.Token ?? CancellationToken.None;
            if (clampedDelay > 0)
                await Task.Delay(clampedDelay, token).ConfigureAwait(false);

            if (!ItemOcrService.IsOcrAvailable)
            {
                ManualScanFinished?.Invoke(new ScreenSyncManualResultDto(
                    Ok: false, Screen: "", Message: "Windows OCR недоступен (установите языки ru/en)", BlackFrame: false));
                return;
            }

            if (_logWatcher.IsInRaid)
            {
                ManualScanFinished?.Invoke(new ScreenSyncManualResultDto(
                    Ok: false, Screen: "", Message: "Автосинхронизация отключена во время рейда", BlackFrame: false));
                return;
            }

            if (!IsEftForegroundWindow(out var rect, out var fullRect))
            {
                UpdateStatus("waiting_eft", "Жду окно Escape from Tarkov", eftForeground: false);
                ManualScanFinished?.Invoke(new ScreenSyncManualResultDto(
                    Ok: false, Screen: "", Message: "Окно Escape from Tarkov не активно или свёрнуто", BlackFrame: false));
                return;
            }

            if (!_settings.Current.ScreenSyncLevel && !_settings.Current.ScreenSyncQuests)
            {
                ManualScanFinished?.Invoke(new ScreenSyncManualResultDto(
                    Ok: false, Screen: "", Message: "Включите распознавание уровня или заданий в настройках", BlackFrame: false));
                return;
            }

            await _scanGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var outcome = await ExecuteScanPassAsync(
                    rect,
                    fullRect,
                    isManual: true,
                    bypassIdenticalSkip: true,
                    token).ConfigureAwait(false);

                ManualScanFinished?.Invoke(outcome.ManualResult);
            }
            finally
            {
                _scanGate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            ManualScanFinished?.Invoke(new ScreenSyncManualResultDto(
                Ok: false, Screen: "", Message: "Сканирование отменено", BlackFrame: false));
        }
        catch (Exception ex)
        {
            ManualScanFinished?.Invoke(new ScreenSyncManualResultDto(
                Ok: false, Screen: "", Message: $"Ошибка сканирования: {ex.Message}", BlackFrame: false));
        }
        finally
        {
            Interlocked.Exchange(ref _manualScanBusy, 0);
        }
    }

    public async Task<ScreenSyncManualResultDto> ScanImageBytesAsync(byte[] bytes)
    {
        if (bytes == null || bytes.Length == 0)
            return new ScreenSyncManualResultDto(false, "", "Пустое изображение", false);

        if (bytes.Length > MaxPasteImageBytes)
            return new ScreenSyncManualResultDto(false, "", "Изображение превышает лимит 12 МБ", false);

        if (!ItemOcrService.IsOcrAvailable)
            return new ScreenSyncManualResultDto(false, "", "Windows OCR недоступен (установите языки ru/en)", false);

        if (!HasSupportedImageHeader(bytes))
            return new ScreenSyncManualResultDto(false, "", "Неподдерживаемый формат (PNG, JPEG, WebP, BMP)", false);

        if (!_settings.Current.ScreenSyncLevel && !_settings.Current.ScreenSyncQuests)
            return new ScreenSyncManualResultDto(false, "", "Включите распознавание уровня или заданий в настройках", false);

        var acquired = await _scanGate.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        if (!acquired)
            return new ScreenSyncManualResultDto(false, "", "Сканирование уже выполняется", false);

        try
        {
            return await Task.Run(async () =>
            {
                using var bmp = await DecodeBitmapFromBytesAsync(bytes).ConfigureAwait(false);
                if (bmp == null)
                    return new ScreenSyncManualResultDto(false, "", "Не удалось декодировать изображение", false);

                if (bmp.Width < 320 || bmp.Height < 200)
                    return new ScreenSyncManualResultDto(false, "", "Изображение слишком маленькое для OCR", false);

                var outcome = await ExecuteBitmapScanAsync(
                    bmp,
                    isManual: true,
                    fromImageBytes: true,
                    CancellationToken.None).ConfigureAwait(false);
                return outcome.ManualResult;
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new ScreenSyncManualResultDto(false, "", $"Ошибка OCR-скана изображения: {ex.Message}", false);
        }
        finally
        {
            _scanGate.Release();
        }
    }

    internal static bool HasSupportedImageHeader(byte[] bytes)
    {
        if (bytes == null || bytes.Length < 12) return false;
        // PNG: 89 50 4E 47 0D 0A 1A 0A
        if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
            bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
            return true;
        // JPEG: FF D8 FF
        if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return true;
        // BMP: 42 4D
        if (bytes[0] == 0x42 && bytes[1] == 0x4D)
            return true;
        // WebP: RIFF....WEBP
        if (bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
            bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
            return true;
        return false;
    }

    private static async Task<Bitmap?> DecodeBitmapFromBytesAsync(byte[] bytes)
    {
        const int maxDim = 7680;
        const long maxPixels = 33_177_600;

        // 1) Fast RAM-only GDI+ path (PNG, JPEG, BMP)
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            using var tmp = Image.FromStream(ms, useEmbeddedColorManagement: false, validateImageData: true);
            if (tmp.Width > 0 && tmp.Height > 0 && tmp.Width <= maxDim && tmp.Height <= maxDim &&
                (long)tmp.Width * tmp.Height <= maxPixels)
            {
                var copy = new Bitmap(tmp.Width, tmp.Height, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(copy))
                {
                    g.DrawImage(tmp, 0, 0, tmp.Width, tmp.Height);
                }
                return copy;
            }
        }
        catch { }

        // 2) Windows.Graphics.Imaging fallback (handles WebP natively in RAM)
        try
        {
            using var ras = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var writer = new Windows.Storage.Streams.DataWriter(ras.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync().AsTask().ConfigureAwait(false);
                await writer.FlushAsync().AsTask().ConfigureAwait(false);
                writer.DetachStream();
            }
            ras.Seek(0);

            var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(ras).AsTask().ConfigureAwait(false);
            if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0 ||
                decoder.PixelWidth > maxDim || decoder.PixelHeight > maxDim ||
                (long)decoder.PixelWidth * decoder.PixelHeight > maxPixels)
                return null;

            using var softBmp = await decoder.GetSoftwareBitmapAsync(
                Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied).AsTask().ConfigureAwait(false);

            int w = softBmp.PixelWidth;
            int h = softBmp.PixelHeight;
            var pixelBytes = new byte[w * h * 4];
            var buffer = new Windows.Storage.Streams.Buffer((uint)pixelBytes.Length);
            softBmp.CopyToBuffer(buffer);
            using (var reader = Windows.Storage.Streams.DataReader.FromBuffer(buffer))
            {
                reader.ReadBytes(pixelBytes);
            }

            var outBmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var lockData = outBmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int rowBytes = w * 4;
                for (int y = 0; y < h; y++)
                    Marshal.Copy(pixelBytes, y * rowBytes, lockData.Scan0 + y * lockData.Stride, rowBytes);
            }
            finally
            {
                outBmp.UnlockBits(lockData);
            }
            return outBmp;
        }
        catch
        {
            return null;
        }
    }

    public ScreenSyncUndoResultDto UndoLastBatch(string? expectedBatchId = null)
    {
        UndoBatch? batch;
        lock (_stateLock)
        {
            if (_undoBatch == null)
            {
                return new ScreenSyncUndoResultDto(
                    Ok: false, BatchId: "", Mode: "", RevertedTasks: 0, RevertedLevel: false,
                    LevelAfter: _settings.Current.PlayerLevel, Summary: "Нет изменений для отката");
            }
            if (!string.IsNullOrWhiteSpace(expectedBatchId) &&
                !string.Equals(_undoBatch.BatchId, expectedBatchId, StringComparison.Ordinal))
            {
                return new ScreenSyncUndoResultDto(
                    Ok: false, BatchId: _undoBatch.BatchId, Mode: _undoBatch.Mode,
                    RevertedTasks: 0, RevertedLevel: false,
                    LevelAfter: _settings.Current.PlayerLevel, Summary: "Пакет отката уже устарел");
            }
            batch = _undoBatch;
            _undoBatch = null;
        }

        int revertedTasks = 0;
        if (batch.Deltas.Count > 0)
        {
            var reverted = _progress.RevertTaskDeltas(
                batch.Mode,
                batch.Deltas,
                $"Откат синхронизации экрана ({batch.BatchId[..Math.Min(6, batch.BatchId.Length)]})");
            revertedTasks = reverted.Count;
        }

        bool revertedLevel = false;
        if (batch.LevelChanged && _settings.Current.PlayerLevel == batch.NewLevel)
        {
            _settings.Update(s => s.PlayerLevel = Math.Clamp(batch.PrevLevel, 1, 79));
            revertedLevel = true;
        }

        var parts = new List<string>();
        if (revertedTasks > 0) parts.Add($"квестов: {revertedTasks}");
        if (revertedLevel) parts.Add($"уровень → {batch.PrevLevel}");
        var summary = parts.Count > 0
            ? $"Откат выполнен ({string.Join(", ", parts)})"
            : "Изменения уже были вручную обновлены — ничего не откатывалось";

        EmitStateIfChanged(force: true);
        return new ScreenSyncUndoResultDto(
            Ok: revertedTasks > 0 || revertedLevel,
            BatchId: batch.BatchId,
            Mode: batch.Mode,
            RevertedTasks: revertedTasks,
            RevertedLevel: revertedLevel,
            LevelAfter: _settings.Current.PlayerLevel,
            Summary: summary);
    }

    private sealed record ScanPassOutcome(int CooldownMs, ScreenSyncManualResultDto ManualResult);

    private async Task<ScanPassOutcome> ExecuteScanPassAsync(
        Rectangle rect,
        Rectangle fullClientRect,
        bool isManual,
        bool bypassIdenticalSkip,
        CancellationToken token)
    {
        var bmp = CaptureIntoReusableBitmap(rect);
        var sig = ComputeSignature(bmp, _prevSig);

        // Black frame detection (exclusive fullscreen blocks GDI CopyFromScreen)
        bool isBlack = sig.MaxLuma <= 4 || sig.AvgLuma < 2.0;
        if (isBlack)
        {
            lock (_stateLock)
            {
                _blackFrameStreak++;
                if (_blackFrameStreak >= 3 || isManual)
                {
                    _blackFrameWarning = true;
                    _status = "black_frame";
                    _reason = "Чёрный кадр — включите «Без рамки»";
                    _lastEftForeground = true;
                }
            }
            EmitStateIfChanged(force: false);
            return new ScanPassOutcome(
                CooldownMs: 1200,
                ManualResult: new ScreenSyncManualResultDto(
                    Ok: false,
                    Screen: "",
                    Message: "Захвачен чёрный кадр — включите режим «Без рамки» (Borderless) в настройках графики EFT",
                    BlackFrame: true));
        }
        else if (sig.AvgLuma >= 5.0)
        {
            lock (_stateLock)
            {
                _blackFrameStreak = 0;
                _blackFrameWarning = false;
            }
        }

        // Idle skip when frame did not meaningfully change (tuned for dark EFT menu transitions)
        if (!bypassIdenticalSkip && _prevSig != null && sig.DiffMad < 0.8 && sig.ChangedRatio < 0.015)
        {
            UpdateStatus("watching", "Жду смены экрана EFT", eftForeground: true);
            return new ScanPassOutcome(
                CooldownMs: 1200,
                ManualResult: new ScreenSyncManualResultDto(true, _lastScreen, "Экран не изменился", false));
        }

        // Brief settle check (wait until UI animation stabilizes, max 700 ms)
        if (!isManual && _prevSig != null && sig.DiffMad > 2.2)
        {
            var settled = await WaitForSettleAsync(rect, sig.Luma, token).ConfigureAwait(false);
            if (settled == null)
            {
                return new ScanPassOutcome(
                    CooldownMs: 3000,
                    ManualResult: new ScreenSyncManualResultDto(false, "", "Окно EFT потеряло фокус", false));
            }
            bmp = _captureBmp!;
            sig = settled;
        }

        _prevSig = sig.Luma;

        var primaryOutcome = await ExecuteBitmapScanAsync(bmp, isManual, fromImageBytes: false, token).ConfigureAwait(false);
        // Ultrawide 21:9 fallback: if centered 16:9 crop sliced off full-width menus, scan full clientRect once
        if (!primaryOutcome.ManualResult.Ok &&
            !primaryOutcome.ManualResult.BlackFrame &&
            fullClientRect.Width > rect.Width + 20 &&
            (primaryOutcome.ManualResult.Screen is "other" or "" or "overall" or "tasks_character" or "tasks_trader") &&
            !_logWatcher.IsInRaid &&
            IsEftForegroundWindow(out _, out var freshFullRect))
        {
            using var fullBmp = new Bitmap(freshFullRect.Width, freshFullRect.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(fullBmp))
            {
                g.CopyFromScreen(freshFullRect.Location, Point.Empty, freshFullRect.Size);
            }
            var fullOutcome = await ExecuteBitmapScanAsync(fullBmp, isManual, fromImageBytes: false, token).ConfigureAwait(false);
            if (fullOutcome.ManualResult.Ok || (primaryOutcome.ManualResult.Screen == "other" && fullOutcome.ManualResult.Screen != "other"))
                return fullOutcome;
        }
        return primaryOutcome;
    }

    private async Task<ScanPassOutcome> ExecuteBitmapScanAsync(
        Bitmap bmp,
        bool isManual,
        bool fromImageBytes,
        CancellationToken token)
    {
        // Abort if disabled mid-way (for auto scans) or entered raid
        if (!fromImageBytes && (_logWatcher.IsInRaid || (!isManual && !_settings.Current.AutoScreenSyncEnabled)))
        {
            return new ScanPassOutcome(
                CooldownMs: 3000,
                ManualResult: new ScreenSyncManualResultDto(false, "", "Сканирование приостановлено", false));
        }

        if (fromImageBytes)
        {
            var imgSig = ComputeSignature(bmp, null);
            if (imgSig.MaxLuma <= 4 || imgSig.AvgLuma < 2.0)
            {
                return new ScanPassOutcome(
                    CooldownMs: 1200,
                    ManualResult: new ScreenSyncManualResultDto(
                        Ok: false,
                        Screen: "",
                        Message: "Изображение полностью чёрное — если снимали из игры, включите режим «Без рамки» (Borderless) в настройках графики EFT",
                        BlackFrame: true));
            }
        }

        UpdateStatus("scanning", fromImageBytes ? "Сканирую изображение..." : "Сканирую экран EFT...", eftForeground: fromImageBytes ? _lastEftForeground : true);

        var mode = _settings.Current.GameMode is "regular" or "pve" or "pvp-season"
            ? _settings.Current.GameMode
            : "regular";

        // 1) Widened header-strip OCR (ny: 0.00..0.22)
        double headerScale = bmp.Height < 900 ? 1.5 : 1.0;
        if (bmp.Height * 0.22 * headerScale < 140)
            headerScale = Math.Min(2.0, 160.0 / Math.Max(1.0, bmp.Height * 0.22));

        List<OcrLineBox> headerLines;
        using (var headerRoi = CropRoi(bmp, 0.00, 0.00, 1.00, 0.22, headerScale, contrast: 1.35))
        {
            headerLines = await ItemOcrService.RecognizeLinesAsync(headerRoi, runRu: true, runEn: true).ConfigureAwait(false);
        }

        var headerTextNorm = FoldToCyrillic(NormalizeTitle(string.Join(" ", headerLines.Select(l => l.Text))));
        bool headerAlsoMentionsTasks = HeaderContainsTaskWord(headerTextNorm);

        var screen = ClassifyHeader(headerLines);
        if (screen is "overall" or "tasks_character" or "tasks_trader")
        {
            // Soft brightness disambiguation only (never vetoes a recognized tab back to "other")
            screen = RefineActiveTabByBrightness(bmp, headerLines, headerScale, screen);
        }

        List<OcrLineBox>? fallbackRu = null;
        List<OcrLineBox>? fallbackEn = null;
        List<OcrLineBox>? fallbackLines = null;
        double fallbackHeight = bmp.Height;

        // 1b) Single full-frame downscaled OCR fallback (<= 1600px wide) when header returned "other"
        if (screen == "other")
        {
            double fbScale = bmp.Width > 1600 ? 1600.0 / bmp.Width : 1.0;
            using (var fullRoi = CropRoi(bmp, 0.00, 0.00, 1.00, 1.00, fbScale, contrast: 1.25))
            {
                fallbackHeight = fullRoi.Height;
                (fallbackRu, fallbackEn) = await ItemOcrService.RecognizeLinesSplitAsync(fullRoi, runRu: true, runEn: true).ConfigureAwait(false);
                fallbackLines = fallbackRu.Count > 0 ? fallbackRu.Concat(fallbackEn).ToList() : fallbackEn;
            }

            if (ParseOverallLevelSplit(fallbackRu, fallbackEn).HasValue)
            {
                screen = "overall";
            }
            else
            {
                var index = EnsureIndexLoaded(mode);
                if (HasFallbackQuestMatch(fallbackRu, index, _settings.Current.PlayerLevel) ||
                    HasFallbackQuestMatch(fallbackEn, index, _settings.Current.PlayerLevel))
                    screen = "tasks_fallback";
            }
        }

        var scanUtc = DateTime.UtcNow.ToString("o");
        lock (_stateLock)
        {
            _lastScreen = screen;
            _lastScanUtc = scanUtc;
        }

        var initialDiagLines = fallbackLines != null && fallbackLines.Count > 0
            ? fallbackLines.Select(l => l.Text)
            : headerLines.Select(l => l.Text);
        SetLastOcrLines(initialDiagLines);

        if (screen == "other")
        {
            ClearPendingConfirmations();
            UpdateStatus("watching", "Откройте «Общее» или «Задания»", eftForeground: fromImageBytes ? _lastEftForeground : true);
            return new ScanPassOutcome(
                CooldownMs: isManual ? 1200 : 2200,
                ManualResult: new ScreenSyncManualResultDto(
                    Ok: false,
                    Screen: "other",
                    Message: "Не найден экран уровня или заданий. Откройте «Персонаж → Общее», «Персонаж → Задания» или вкладку «Задания» у торговца",
                    BlackFrame: false));
        }

        // 2) Dispatch screen-specific body ROI OCR
        if (screen == "overall")
        {
            ClearPendingTaskConfirms();
            if (!_settings.Current.ScreenSyncLevel)
            {
                UpdateStatus("watching", "Скан уровня выключен", eftForeground: fromImageBytes ? _lastEftForeground : true);
                return new ScanPassOutcome(
                    CooldownMs: 2200,
                    ManualResult: new ScreenSyncManualResultDto(true, "overall", "Распознавание уровня выключено в настройках", false));
            }

            var overallOutcome = await HandleOverallScreenAsync(bmp, mode, isManual, fromImageBytes, fallbackRu, fallbackEn).ConfigureAwait(false);
            // If header mentioned both "Общее" and "Задания" and no level was read (not a conflict), retry as tasks_character
            if (!overallOutcome.ManualResult.Ok &&
                headerAlsoMentionsTasks &&
                _settings.Current.ScreenSyncQuests &&
                !(overallOutcome.ManualResult.Message?.Contains("Расхождение", StringComparison.OrdinalIgnoreCase) ?? false))
            {
                lock (_stateLock) { _lastScreen = "tasks_character"; }
                return await HandleTasksScreenAsync(
                    bmp, "tasks_character", mode, headerLines, isManual, fromImageBytes, prefetchedRu: null, prefetchedEn: null, prefetchedHeight: 0).ConfigureAwait(false);
            }
            return overallOutcome;
        }

        if (screen is "tasks_character" or "tasks_trader" or "tasks_fallback")
        {
            ClearPendingLevelConfirm();
            if (!_settings.Current.ScreenSyncQuests)
            {
                UpdateStatus("watching", "Скан заданий выключен", eftForeground: fromImageBytes ? _lastEftForeground : true);
                return new ScanPassOutcome(
                    CooldownMs: 1200,
                    ManualResult: new ScreenSyncManualResultDto(true, screen, "Распознавание заданий выключено в настройках", false));
            }

            return await HandleTasksScreenAsync(
                bmp,
                screen,
                mode,
                headerLines,
                isManual,
                fromImageBytes,
                prefetchedRu: screen == "tasks_fallback" ? fallbackRu : null,
                prefetchedEn: screen == "tasks_fallback" ? fallbackEn : null,
                prefetchedHeight: screen == "tasks_fallback" ? fallbackHeight : 0).ConfigureAwait(false);
        }

        return new ScanPassOutcome(2200, new ScreenSyncManualResultDto(false, screen, "Не удалось определить экран", false));
    }

    private async Task<FrameSignature?> WaitForSettleAsync(Rectangle rect, byte[] prevLuma, CancellationToken token)
    {
        var started = DateTime.UtcNow;
        byte[] last = prevLuma;
        FrameSignature? latest = null;
        while ((DateTime.UtcNow - started).TotalMilliseconds < 700)
        {
            await Task.Delay(200, token).ConfigureAwait(false);
            if (_logWatcher.IsInRaid || !IsEftForegroundWindow(out var curRect))
                return null;
            var curBmp = CaptureIntoReusableBitmap(curRect);
            latest = ComputeSignature(curBmp, last);
            last = latest.Luma;
            if (latest.DiffMad <= 2.2)
                return latest;
        }
        return latest;
    }

    private void ClearPendingLevelConfirm()
    {
        lock (_stateLock)
        {
            _pendingLevelValue = null;
            _pendingLevelUntilUtc = DateTime.MinValue;
        }
    }

    private void ClearPendingTaskConfirms()
    {
        lock (_stateLock)
        {
            _pendingTaskConfirms.Clear();
        }
    }

    private async Task<ScanPassOutcome> HandleOverallScreenAsync(
        Bitmap bmp,
        string mode,
        bool isManual,
        bool fromImageBytes,
        IReadOnlyList<OcrLineBox>? fallbackRu,
        IReadOnlyList<OcrLineBox>? fallbackEn)
    {
        double roiScale = bmp.Height < 1000 ? 2.0 : 1.5;

        int? lvlA;
        List<OcrLineBox> linesA;
        using (var roiA = CropRoi(bmp, 0.02, 0.14, 0.46, 0.41, roiScale, contrast: 1.35))
        {
            var (ruA, enA) = await ItemOcrService.RecognizeLinesSplitAsync(roiA, runRu: true, runEn: true).ConfigureAwait(false);
            linesA = ruA.Count > 0 ? ruA : enA;
            lvlA = ParseOverallLevelSplit(ruA, enA);
        }

        int? lvlOrig;
        List<OcrLineBox> linesOrig;
        using (var roiOrig = CropRoi(bmp, 0.02, 0.14, 0.46, 0.41, roiScale, contrast: 1.0))
        {
            var (ruO, enO) = await ItemOcrService.RecognizeLinesSplitAsync(roiOrig, runRu: true, runEn: true).ConfigureAwait(false);
            linesOrig = ruO.Count > 0 ? ruO : enO;
            lvlOrig = ParseOverallLevelSplit(ruO, enO);
        }

        int? lvlB;
        List<OcrLineBox> linesB;
        using (var roiB = CropRoi(bmp, 0.02, 0.14, 0.46, 0.41, roiScale, contrast: 1.75))
        {
            var (ruB, enB) = await ItemOcrService.RecognizeLinesSplitAsync(roiB, runRu: true, runEn: true).ConfigureAwait(false);
            linesB = ruB.Count > 0 ? ruB : enB;
            lvlB = ParseOverallLevelSplit(ruB, enB);
        }

        var diagSource = linesA.Count > 0 ? linesA : (linesOrig.Count > 0 ? linesOrig : (linesB.Count > 0 ? linesB : (fallbackRu ?? fallbackEn ?? Array.Empty<OcrLineBox>())));
        var diagSanitized = SanitizeOcrLines(diagSource.Select(l => l.Text));
        if (diagSanitized.Count > 0)
            SetLastOcrLines(diagSanitized);

        var readings = new List<int>(4);
        if (lvlA.HasValue) readings.Add(lvlA.Value);
        if (lvlOrig.HasValue) readings.Add(lvlOrig.Value);
        if (lvlB.HasValue) readings.Add(lvlB.Value);
        if (readings.Count == 0 && (fallbackRu != null || fallbackEn != null))
        {
            var lvlFb = ParseOverallLevelSplit(fallbackRu, fallbackEn);
            if (lvlFb.HasValue) readings.Add(lvlFb.Value);
        }

        var distinctLevels = readings.Distinct().ToList();
        if (distinctLevels.Count != 1)
        {
            ClearPendingLevelConfirm();
            string failMsg = distinctLevels.Count > 1
                ? "Расхождение при чтении уровня ЧВК — попробуйте снова"
                : "Не удалось уверенно считать уровень ЧВК на экране «Общее»";
            UpdateStatus("watching", distinctLevels.Count > 1 ? "Расхождение уровня ЧВК" : "Уровень ЧВК не найден", eftForeground: fromImageBytes ? _lastEftForeground : true);
            return new ScanPassOutcome(
                CooldownMs: 2200,
                ManualResult: new ScreenSyncManualResultDto(
                    Ok: false, Screen: "overall", Message: failMsg, BlackFrame: false));
        }

        int detectedLevel = distinctLevels[0];
        bool singlePassOnly = readings.Count == 1;
        int oldLevel = _settings.Current.PlayerLevel;
        if (detectedLevel == oldLevel)
        {
            ClearPendingLevelConfirm();
            RecordLastSuccess(mode, detectedLevel, $"Ур. {detectedLevel}");
            UpdateStatus("watching", $"Уровень ЧВК актуален ({detectedLevel})", eftForeground: fromImageBytes ? _lastEftForeground : true);
            if (fromImageBytes)
            {
                PreviewReady?.Invoke(new ScreenSyncPreviewDto(
                    Screen: "overall",
                    DetectedLevel: detectedLevel,
                    Suggestions: new List<ScreenSyncSuggestion>(),
                    RawLines: diagSanitized,
                    Message: $"Уровень ЧВК уже актуален: {detectedLevel}"));
            }
            return new ScanPassOutcome(
                CooldownMs: 2200,
                ManualResult: new ScreenSyncManualResultDto(
                    Ok: true, Screen: "overall", Message: $"Уровень ЧВК уже актуален: {detectedLevel}", BlackFrame: false));
        }

        bool suspicious = Math.Abs(detectedLevel - oldLevel) > 15 || detectedLevel < oldLevel;
        if (suspicious)
        {
            if (fromImageBytes)
            {
                var confirmMsg = $"Распознан уровень {detectedLevel} (сейчас {oldLevel}). Подтвердите применение";
                UpdateStatus("watching", $"Найден уровень {detectedLevel} — жду подтверждения", eftForeground: _lastEftForeground);
                PreviewReady?.Invoke(new ScreenSyncPreviewDto(
                    Screen: "overall",
                    DetectedLevel: detectedLevel,
                    Suggestions: new List<ScreenSyncSuggestion>(),
                    RawLines: diagSanitized,
                    Message: confirmMsg));
                return new ScanPassOutcome(
                    CooldownMs: 1500,
                    ManualResult: new ScreenSyncManualResultDto(
                        Ok: true, Screen: "overall", Message: confirmMsg, BlackFrame: false));
            }

            bool confirmed;
            lock (_stateLock)
            {
                if (_pendingLevelValue == detectedLevel && DateTime.UtcNow <= _pendingLevelUntilUtc)
                {
                    confirmed = true;
                    _pendingLevelValue = null;
                    _pendingLevelUntilUtc = DateTime.MinValue;
                }
                else
                {
                    confirmed = false;
                    _pendingLevelValue = detectedLevel;
                    _pendingLevelUntilUtc = DateTime.UtcNow.AddSeconds(10);
                }
            }

            if (!confirmed)
            {
                var waitReason = singlePassOnly
                    ? $"Уровень {detectedLevel} (1 проход) — повторная проверка"
                    : $"Проверка уровня {detectedLevel}...";
                UpdateStatus("watching", waitReason, eftForeground: true);
                PreviewReady?.Invoke(new ScreenSyncPreviewDto(
                    Screen: "overall",
                    DetectedLevel: detectedLevel,
                    Suggestions: new List<ScreenSyncSuggestion>(),
                    RawLines: diagSanitized,
                    Message: $"Резкое изменение уровня ({oldLevel} → {detectedLevel}) — подтвердите или повторите скан"));
                return new ScanPassOutcome(
                    CooldownMs: 1500,
                    ManualResult: new ScreenSyncManualResultDto(
                        Ok: true, Screen: "overall",
                        Message: $"Резкое изменение уровня ({oldLevel} → {detectedLevel}). Нажмите «Сканировать сейчас» ещё раз или подтвердите",
                        BlackFrame: false));
            }
        }
        else
        {
            ClearPendingLevelConfirm();
        }

        if (!fromImageBytes && (_logWatcher.IsInRaid || (!isManual && !_settings.Current.AutoScreenSyncEnabled)))
        {
            return new ScanPassOutcome(3000, new ScreenSyncManualResultDto(false, "overall", "Синхронизация остановлена", false));
        }

        // Never overwrite Nickname!
        _settings.Update(s => s.PlayerLevel = Math.Clamp(detectedLevel, 1, 79));
        RecordLastSuccess(mode, detectedLevel, $"Ур. {detectedLevel}");

        var batchId = Guid.NewGuid().ToString("N");
        var summary = $"Уровень ЧВК обновлён: {oldLevel} → {detectedLevel}";
        var stats = new ScreenSyncLastStats(0, 0, 0, LevelChanged: true);
        lock (_stateLock)
        {
            _lastAppliedUtc = DateTime.UtcNow.ToString("o");
            _lastStats = stats;
            _undoBatch = new UndoBatch(
                BatchId: batchId,
                Mode: mode,
                Summary: summary,
                Deltas: new List<TaskStatusDelta>(),
                LevelChanged: true,
                PrevLevel: oldLevel,
                NewLevel: detectedLevel);
        }

        UpdateStatus("watching", summary, eftForeground: fromImageBytes ? _lastEftForeground : true);
        BatchApplied?.Invoke(new ScreenSyncAppliedDto(
            BatchId: batchId,
            Mode: mode,
            Screen: "overall",
            Summary: summary,
            TasksAddedActive: 0,
            TasksCompleted: 0,
            TasksFailed: 0,
            SkippedAmbiguous: 0,
            LevelBefore: oldLevel,
            LevelAfter: detectedLevel,
            LevelChanged: true,
            CanUndo: true,
            Items: new List<ScreenSyncAppliedItem>()));

        if (fromImageBytes)
        {
            PreviewReady?.Invoke(new ScreenSyncPreviewDto(
                Screen: "overall",
                DetectedLevel: detectedLevel,
                Suggestions: new List<ScreenSyncSuggestion>(),
                RawLines: diagSanitized,
                Message: summary));
        }

        return new ScanPassOutcome(
            CooldownMs: 2200,
            ManualResult: new ScreenSyncManualResultDto(true, "overall", summary, false));
    }

    private async Task<ScanPassOutcome> HandleTasksScreenAsync(
        Bitmap bmp,
        string screen,
        string mode,
        IReadOnlyList<OcrLineBox> headerLines,
        bool isManual,
        bool fromImageBytes,
        IReadOnlyList<OcrLineBox>? prefetchedRu,
        IReadOnlyList<OcrLineBox>? prefetchedEn,
        double prefetchedHeight)
    {
        var index = EnsureIndexLoaded(mode);
        if (index.AllTasks.Count == 0)
        {
            UpdateStatus("watching", "Кэш заданий пуст — обновите данные", eftForeground: fromImageBytes ? _lastEftForeground : true);
            return new ScanPassOutcome(
                CooldownMs: 2200,
                ManualResult: new ScreenSyncManualResultDto(
                    Ok: false, Screen: screen,
                    Message: "Локальная база заданий пуста — сначала выполните синхронизацию данных", BlackFrame: false));
        }

        string traderIdFilter = "";
        if (screen == "tasks_trader")
        {
            traderIdFilter = DetectTraderIdFromLines(headerLines, index);
            if (string.IsNullOrEmpty(traderIdFilter))
            {
                double tScale = bmp.Height < 1000 ? 1.5 : 1.0;
                using var traderRoi = CropRoi(bmp, 0.02, 0.02, 0.48, 0.14, tScale, contrast: 1.35);
                var traderLines = await ItemOcrService.RecognizeLinesAsync(traderRoi, runRu: true, runEn: true).ConfigureAwait(false);
                traderIdFilter = DetectTraderIdFromLines(traderLines, index);
            }
        }

        int minSuggestionLen = screen == "tasks_fallback" ? 7 : 4;
        List<OcrLineBox> bodyRu;
        List<OcrLineBox> bodyEn;
        double roiHeight;
        TaskParseResultV2 parseRes;

        if ((prefetchedRu != null && prefetchedRu.Count > 0) || (prefetchedEn != null && prefetchedEn.Count > 0))
        {
            bodyRu = prefetchedRu?.ToList() ?? new List<OcrLineBox>();
            bodyEn = prefetchedEn?.ToList() ?? new List<OcrLineBox>();
            roiHeight = prefetchedHeight > 0 ? prefetchedHeight : bmp.Height;
            parseRes = ParseTaskLinesSplit(bodyRu, bodyEn, roiHeight, traderIdFilter, _settings.Current.PlayerLevel, index, minSuggestionLen);
        }
        else
        {
            double bodyScale = bmp.Height < 1000 ? 1.5 : 1.2;
            // Widened ROI for EFT 1.3.5.1 layouts
            double nx = 0.02;
            double ny = 0.12;
            double nw = screen == "tasks_trader" ? 0.53 : 0.93;
            double nh = 0.82;

            using (var bodyRoi = CropRoi(bmp, nx, ny, nw, nh, bodyScale, contrast: 1.40))
            {
                roiHeight = bodyRoi.Height;
                (bodyRu, bodyEn) = await ItemOcrService.RecognizeLinesSplitAsync(bodyRoi, runRu: true, runEn: true).ConfigureAwait(false);
            }

            parseRes = ParseTaskLinesSplit(bodyRu, bodyEn, roiHeight, traderIdFilter, _settings.Current.PlayerLevel, index, minSuggestionLen);

            // Second contrast-free pass at higher scale preserves colored status badges ("В процессе", "Готово к сдаче", "Выполнено")
            if (screen == "tasks_character" && (parseRes.Matches.Count == 0 || parseRes.Matches.Count < parseRes.Suggestions.Count))
            {
                double bodyScale2 = Math.Max(bodyScale, 1.8);
                List<OcrLineBox> bodyRu2;
                List<OcrLineBox> bodyEn2;
                double roiHeight2;
                using (var bodyRoi2 = CropRoi(bmp, nx, ny, nw, nh, bodyScale2, contrast: 1.0))
                {
                    roiHeight2 = bodyRoi2.Height;
                    (bodyRu2, bodyEn2) = await ItemOcrService.RecognizeLinesSplitAsync(bodyRoi2, runRu: true, runEn: true).ConfigureAwait(false);
                }
                var parseRes2 = ParseTaskLinesSplit(bodyRu2, bodyEn2, roiHeight2, traderIdFilter, _settings.Current.PlayerLevel, index, minSuggestionLen);
                if (parseRes2.Matches.Count > parseRes.Matches.Count ||
                    (parseRes2.Matches.Count == parseRes.Matches.Count && parseRes2.Suggestions.Count > parseRes.Suggestions.Count))
                {
                    parseRes = parseRes2;
                    bodyRu = bodyRu2;
                    bodyEn = bodyEn2;
                }
            }
        }

        var diagLines = bodyRu.Count > 0 ? bodyRu : bodyEn;
        var diagSanitized = SanitizeOcrLines(diagLines.Select(l => l.Text));
        if (diagSanitized.Count > 0)
            SetLastOcrLines(diagSanitized);

        var currentSnap = _progress.GetMode(mode);

        var candidatesToApply = new List<(ParsedTaskMatch Match, string PrevStatus)>();
        var seenConfirmKeys = new HashSet<(string taskId, string status)>();
        var handledTaskIds = new HashSet<string>(StringComparer.Ordinal);
        bool waitingConfirm = false;

        HashSet<string>? suppressed;
        lock (_stateLock)
        {
            suppressed = _suppressedByMode.TryGetValue(mode, out var sup) && sup.Count > 0
                ? new HashSet<string>(sup, StringComparer.Ordinal)
                : null;

            foreach (var match in parseRes.Matches)
            {
                handledTaskIds.Add(match.TaskId);
                if (suppressed != null && suppressed.Contains(match.TaskId) && match.Status == "active")
                    continue;
                var prev = GetCurrentTaskStatus(currentSnap, match.TaskId);
                if (!IsAllowedTransition(prev, match.Status))
                    continue;

                bool needsConfirm =
                    !fromImageBytes &&
                    (match.Status is "complete" or "failed") &&
                    ((!match.ExactMatch && match.Score <= 0.96) || !match.ExactStatus);

                if (needsConfirm)
                {
                    var key = (match.TaskId, match.Status);
                    seenConfirmKeys.Add(key);
                    var count = _pendingTaskConfirms.TryGetValue(key, out var c) ? c + 1 : 1;
                    _pendingTaskConfirms[key] = count;
                    if (count < 2)
                    {
                        waitingConfirm = true;
                        continue;
                    }
                    _pendingTaskConfirms.Remove(key);
                }

                candidatesToApply.Add((match, prev));
            }

            // Prune stale pending confirmations not present in the current frame
            foreach (var k in _pendingTaskConfirms.Keys.Where(k => !seenConfirmKeys.Contains(k)).ToList())
                _pendingTaskConfirms.Remove(k);
        }

        // Auto-add matched titles without explicit status words straight into active quests
        // (respects completed/failed/deferred/explicit-ignore and ambiguous duplicates; full Undo supported!)
        var deferredSet = currentSnap.DeferredTasks;
        var suggestions = new List<ScreenSyncSuggestion>();
        foreach (var sug in parseRes.Suggestions)
        {
            if (handledTaskIds.Contains(sug.TaskId))
                continue;
            if (suppressed != null && suppressed.Contains(sug.TaskId))
                continue;
            var curStatus = GetCurrentTaskStatus(currentSnap, sug.TaskId);
            if (curStatus is "active" or "complete" or "failed")
                continue;
            if (deferredSet != null && deferredSet.Contains(sug.TaskId))
                continue;

            handledTaskIds.Add(sug.TaskId);
            candidatesToApply.Add((
                new ParsedTaskMatch(
                    TaskId: sug.TaskId,
                    Name: sug.Name,
                    Status: "active",
                    ExactMatch: sug.ExactMatch,
                    ExactStatus: false,
                    Score: sug.Score,
                    MatchedText: sug.MatchedText),
                curStatus));
        }

        if (!fromImageBytes && (_logWatcher.IsInRaid || (!isManual && !_settings.Current.AutoScreenSyncEnabled)))
        {
            return new ScanPassOutcome(3000, new ScreenSyncManualResultDto(false, screen, "Синхронизация остановлена", false));
        }

        void EmitSuggestionsIfRelevant(string previewMessage)
        {
            if (suggestions.Count == 0 && !fromImageBytes)
                return;
            var key = screen + "|" + string.Join(",", suggestions.Select(s => s.TaskId).OrderBy(x => x, StringComparer.Ordinal));
            bool shouldSend;
            lock (_stateLock)
            {
                shouldSend = isManual || fromImageBytes || key != _lastSuggestionsKey;
                if (shouldSend) _lastSuggestionsKey = key;
            }
            if (shouldSend && (suggestions.Count > 0 || fromImageBytes))
            {
                PreviewReady?.Invoke(new ScreenSyncPreviewDto(
                    Screen: screen,
                    DetectedLevel: null,
                    Suggestions: suggestions,
                    RawLines: diagSanitized,
                    Message: previewMessage));
            }
        }

        if (candidatesToApply.Count == 0)
        {
            if (parseRes.Matches.Count > 0)
            {
                var activeCount = currentSnap.ActiveTasks.Count;
                RecordLastSuccess(mode, _settings.Current.PlayerLevel, $"{activeCount} кв.");
            }

            string msg;
            if (waitingConfirm)
                msg = "Найдены задания — повторная проверка на следующем кадре";
            else if (suggestions.Count > 0)
                msg = $"Найдены кандидаты без статуса ({suggestions.Count}) — подтвердите в списке";
            else if (parseRes.Matches.Count > 0)
                msg = $"Актуально: распознано заданий {parseRes.Matches.Count}, новых изменений нет";
            else
                msg = "На экране не найдены однозначные задания";
            if (parseRes.SkippedAmbiguous > 0)
                msg += $" (пропущено неоднозначных: {parseRes.SkippedAmbiguous})";

            UpdateStatus("watching", msg, eftForeground: fromImageBytes ? _lastEftForeground : true);
            EmitSuggestionsIfRelevant(msg);
            return new ScanPassOutcome(
                CooldownMs: waitingConfirm ? 1200 : 1000,
                ManualResult: new ScreenSyncManualResultDto(
                    Ok: parseRes.Matches.Count > 0 || suggestions.Count > 0,
                    Screen: screen,
                    Message: msg,
                    BlackFrame: false));
        }

        var updates = candidatesToApply.Select(c => (c.Match.TaskId, c.Match.Status)).ToList();
        var deltas = _progress.ApplyScreenSyncTasks(
            mode,
            updates,
            $"Синхронизация с экрана ({DateTime.Now:HH:mm:ss})");

        if (deltas.Count == 0)
        {
            if (parseRes.Matches.Count > 0)
            {
                var activeCount = _progress.GetMode(mode).ActiveTasks.Count;
                RecordLastSuccess(mode, _settings.Current.PlayerLevel, $"{activeCount} кв.");
            }

            string msg = suggestions.Count > 0
                ? $"Найдены кандидаты без статуса ({suggestions.Count}) — подтвердите в списке"
                : "Новых изменений нет";
            UpdateStatus("watching", msg, eftForeground: fromImageBytes ? _lastEftForeground : true);
            EmitSuggestionsIfRelevant(msg);
            return new ScanPassOutcome(
                CooldownMs: 1000,
                ManualResult: new ScreenSyncManualResultDto(true, screen, msg, false));
        }

        var nameById = index.AllTasks.ToDictionary(t => t.TaskId, t => t.Name, StringComparer.Ordinal);
        var items = deltas.Select(d => new ScreenSyncAppliedItem(
            d.TaskId,
            nameById.TryGetValue(d.TaskId, out var nm) ? nm : d.TaskId,
            d.PrevStatus,
            d.NewStatus)).ToList();

        int addedActive = deltas.Count(d => d.NewStatus == "active");
        int completed = deltas.Count(d => d.NewStatus == "complete");
        int failed = deltas.Count(d => d.NewStatus == "failed");

        var summaryParts = new List<string>();
        if (addedActive > 0) summaryParts.Add($"+{addedActive} активн.");
        if (completed > 0) summaryParts.Add($"✓{completed} выполн.");
        if (failed > 0) summaryParts.Add($"×{failed} провал.");
        var summary = $"С экрана: {string.Join(" · ", summaryParts)}";
        if (suggestions.Count > 0)
            summary += $" · кандидатов: {suggestions.Count}";
        if (parseRes.SkippedAmbiguous > 0)
            summary += $" (пропущено: {parseRes.SkippedAmbiguous})";

        var batchId = Guid.NewGuid().ToString("N");
        var stats = new ScreenSyncLastStats(addedActive, completed, failed, LevelChanged: false);
        var curLevel = _settings.Current.PlayerLevel;
        var curActiveCount = _progress.GetMode(mode).ActiveTasks.Count;
        RecordLastSuccess(mode, curLevel, $"{curActiveCount} кв.");
        lock (_stateLock)
        {
            _lastAppliedUtc = DateTime.UtcNow.ToString("o");
            _lastStats = stats;
            _undoBatch = new UndoBatch(
                BatchId: batchId,
                Mode: mode,
                Summary: summary,
                Deltas: deltas,
                LevelChanged: false,
                PrevLevel: curLevel,
                NewLevel: curLevel);
        }

        UpdateStatus("watching", summary, eftForeground: fromImageBytes ? _lastEftForeground : true);
        BatchApplied?.Invoke(new ScreenSyncAppliedDto(
            BatchId: batchId,
            Mode: mode,
            Screen: screen,
            Summary: summary,
            TasksAddedActive: addedActive,
            TasksCompleted: completed,
            TasksFailed: failed,
            SkippedAmbiguous: parseRes.SkippedAmbiguous,
            LevelBefore: curLevel,
            LevelAfter: curLevel,
            LevelChanged: false,
            CanUndo: true,
            Items: items));

        if (suggestions.Count > 0)
            EmitSuggestionsIfRelevant($"Применено: {items.Count}. Ещё найдены кандидаты без статуса: {suggestions.Count}");

        return new ScanPassOutcome(
            CooldownMs: 1000,
            ManualResult: new ScreenSyncManualResultDto(true, screen, summary, false));
    }

    private static string GetCurrentTaskStatus(ModeProgress mp, string taskId)
    {
        if (mp.CompletedTasks.Contains(taskId)) return "complete";
        if (mp.ActiveTasks.Contains(taskId)) return "active";
        if (mp.FailedTasks.Contains(taskId)) return "failed";
        return "none";
    }

    private static bool IsAllowedTransition(string cur, string next)
    {
        if (cur == next) return false;
        return cur switch
        {
            "none" => next is "active" or "complete" or "failed",
            "active" => next is "complete" or "failed",
            "failed" => next is "active" or "complete",
            _ => false
        };
    }

    private ScreenSyncTaskIndex EnsureIndexLoaded(string mode)
    {
        var safeMode = mode is "regular" or "pve" or "pvp-season" ? mode : "regular";
        var dir = Path.Combine(_settings.CacheDir, safeMode);
        var tasksPath = Path.Combine(dir, "tasks.json");
        var tradersPath = Path.Combine(dir, "traders.json");
        var tasksTs = GetWriteUtc(tasksPath);
        var tradersTs = GetWriteUtc(tradersPath);
        var seasonSuppPath = safeMode == "pvp-season" ? ResolveSeasonSupplementPath() : "";
        var seasonSuppTs = string.IsNullOrEmpty(seasonSuppPath) ? DateTime.MinValue : GetWriteUtc(seasonSuppPath);

        lock (_indexLock)
        {
            if (_loadedMode == safeMode &&
                _index.AllTasks.Count > 0 &&
                tasksTs == _loadedTasksWriteUtc &&
                tradersTs == _loadedTradersWriteUtc &&
                seasonSuppTs == _loadedSeasonSuppWriteUtc)
            {
                return _index;
            }

            string? tasksJson = null;
            string? tradersJson = null;
            string? seasonSuppJson = null;
            try
            {
                if (File.Exists(tasksPath)) tasksJson = File.ReadAllText(tasksPath);
                if (File.Exists(tradersPath)) tradersJson = File.ReadAllText(tradersPath);
                if (!string.IsNullOrEmpty(seasonSuppPath) && File.Exists(seasonSuppPath))
                    seasonSuppJson = File.ReadAllText(seasonSuppPath);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ScreenSyncService index read failed: {ex.Message}");
            }

            _index = BuildTaskIndex(tasksJson, tradersJson, seasonSuppJson);
            _loadedMode = safeMode;
            _loadedTasksWriteUtc = tasksTs;
            _loadedTradersWriteUtc = tradersTs;
            _loadedSeasonSuppWriteUtc = seasonSuppTs;
            return _index;
        }
    }

    private static string ResolveSeasonSupplementPath()
    {
        var p1 = Path.Combine(AppContext.BaseDirectory, "ui", "data", "untar-season.json");
        if (File.Exists(p1)) return p1;
        var p2 = Path.Combine(Directory.GetCurrentDirectory(), "ui", "data", "untar-season.json");
        return File.Exists(p2) ? p2 : "";
    }

    internal static ScreenSyncTaskIndex BuildTaskIndex(string? tasksJson, string? tradersJson, string? seasonSuppJson = null)
    {
        var allTasks = new List<TaskIndexEntry>();
        var byRu = new Dictionary<string, List<TaskIndexEntry>>(StringComparer.Ordinal);
        var byEn = new Dictionary<string, List<TaskIndexEntry>>(StringComparer.Ordinal);
        var traderAliasToId = new Dictionary<string, string>(StringComparer.Ordinal);
        var traderIdToName = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (tid, aliases) in BuiltInTraderAliases)
        {
            foreach (var alias in aliases)
            {
                var norm = NormalizeTitle(alias);
                if (!string.IsNullOrEmpty(norm))
                    traderAliasToId[norm] = tid;
            }
        }

        if (!string.IsNullOrWhiteSpace(tradersJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(tradersJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in doc.RootElement.EnumerateObject())
                    {
                        var tid = p.Name;
                        var name = p.Value.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                        var normName = p.Value.TryGetProperty("normalizedName", out var nnEl) ? (nnEl.GetString() ?? "") : "";
                        if (!string.IsNullOrEmpty(name))
                        {
                            traderIdToName[tid] = name;
                            var k = NormalizeTitle(name);
                            if (!string.IsNullOrEmpty(k)) traderAliasToId[k] = tid;
                        }
                        if (!string.IsNullOrEmpty(normName))
                        {
                            var k = NormalizeTitle(normName);
                            if (!string.IsNullOrEmpty(k)) traderAliasToId[k] = tid;
                            var k2 = NormalizeTitle(normName.Replace('-', ' '));
                            if (!string.IsNullOrEmpty(k2)) traderAliasToId[k2] = tid;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ScreenSyncService traders parse failed: {ex.Message}");
            }
        }

        static void AddUnique(Dictionary<string, List<TaskIndexEntry>> dict, string key, TaskIndexEntry entry)
        {
            if (string.IsNullOrEmpty(key)) return;
            if (!dict.TryGetValue(key, out var list))
            {
                list = new List<TaskIndexEntry>();
                dict[key] = list;
            }
            if (list.All(x => x.TaskId != entry.TaskId))
                list.Add(entry);
        }

        if (!string.IsNullOrWhiteSpace(tasksJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(tasksJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in doc.RootElement.EnumerateObject())
                    {
                        var v = p.Value;
                        var id = v.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? p.Name) : p.Name;
                        var name = v.TryGetProperty("name", out var nameEl) ? (nameEl.GetString() ?? "") : "";
                        var trader = v.TryGetProperty("trader", out var trEl) ? (trEl.GetString() ?? "") : "";
                        var minLvl = v.TryGetProperty("minLvl", out var mlEl) && mlEl.ValueKind == JsonValueKind.Number
                            ? mlEl.GetInt32()
                            : 0;
                        var wiki = v.TryGetProperty("wiki", out var wkEl) ? (wkEl.GetString() ?? "") : "";

                        var ruNorm = NormalizeTitle(name);
                        var (enFull, enClean) = ExtractWikiEnSlug(wiki);

                        if (string.IsNullOrEmpty(id) || (string.IsNullOrEmpty(ruNorm) && string.IsNullOrEmpty(enFull)))
                            continue;

                        var entry = new TaskIndexEntry(id, name, ruNorm, enFull, enClean, trader, minLvl);
                        allTasks.Add(entry);
                        AddUnique(byRu, ruNorm, entry);
                        AddUnique(byEn, enFull, entry);
                        if (!string.IsNullOrEmpty(enClean) && enClean != enFull)
                            AddUnique(byEn, enClean, entry);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ScreenSyncService tasks parse failed: {ex.Message}");
            }
        }

        if (!string.IsNullOrWhiteSpace(seasonSuppJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(seasonSuppJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("quests", out var qArr) &&
                    qArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var v in qArr.EnumerateArray())
                    {
                        if (v.ValueKind != JsonValueKind.Object) continue;
                        var id = v.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "";
                        var name = v.TryGetProperty("name", out var nameEl) ? (nameEl.GetString() ?? "") : "";
                        var enName = v.TryGetProperty("enName", out var enEl) ? (enEl.GetString() ?? "") : "";
                        var trader = v.TryGetProperty("trader", out var trEl) ? (trEl.GetString() ?? "5935c25fb3acc3127c3d8cd9") : "5935c25fb3acc3127c3d8cd9";
                        var minLvl = v.TryGetProperty("minLvl", out var mlEl) && mlEl.ValueKind == JsonValueKind.Number
                            ? mlEl.GetInt32()
                            : 1;
                        var wiki = v.TryGetProperty("wiki", out var wkEl) ? (wkEl.GetString() ?? "") : "";

                        var ruNorm = NormalizeTitle(name);
                        var (wikiFull, wikiClean) = ExtractWikiEnSlug(wiki);
                        var enFull = !string.IsNullOrWhiteSpace(enName) ? NormalizeTitle(enName) : wikiFull;
                        var enClean = !string.IsNullOrEmpty(wikiClean) ? wikiClean : enFull;

                        if (string.IsNullOrEmpty(id) || (string.IsNullOrEmpty(ruNorm) && string.IsNullOrEmpty(enFull)))
                            continue;
                        if ((!string.IsNullOrEmpty(ruNorm) && byRu.ContainsKey(ruNorm)) ||
                            (!string.IsNullOrEmpty(enFull) && byEn.ContainsKey(enFull)))
                            continue;

                        var entry = new TaskIndexEntry(id, name, ruNorm, enFull, enClean, trader, minLvl);
                        allTasks.Add(entry);
                        AddUnique(byRu, ruNorm, entry);
                        AddUnique(byEn, enFull, entry);
                        if (!string.IsNullOrEmpty(enClean) && enClean != enFull)
                            AddUnique(byEn, enClean, entry);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ScreenSyncService season supplement parse failed: {ex.Message}");
            }
        }

        return new ScreenSyncTaskIndex
        {
            AllTasks = allTasks,
            ByRuExact = byRu,
            ByEnExact = byEn,
            TraderAliasToId = traderAliasToId,
            TraderIdToName = traderIdToName
        };
    }

    private static DateTime GetWriteUtc(string path)
    {
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue; }
        catch { return DateTime.MinValue; }
    }

    // ─────────────────────────── Pure / Unit-Testable Helpers ───────────────────────────

    internal static (string FullSlug, string CleanSlug) ExtractWikiEnSlug(string? wikiUrl)
    {
        if (string.IsNullOrWhiteSpace(wikiUrl)) return ("", "");
        var raw = wikiUrl.Trim();
        string seg;
        int wikiIdx = raw.IndexOf("/wiki/", StringComparison.OrdinalIgnoreCase);
        if (wikiIdx >= 0)
        {
            seg = raw[(wikiIdx + 6)..];
        }
        else if (Uri.TryCreate(raw, UriKind.Absolute, out var uri))
        {
            seg = uri.Segments.LastOrDefault() ?? "";
        }
        else
        {
            var slashIdx = raw.LastIndexOf('/');
            seg = slashIdx >= 0 ? raw[(slashIdx + 1)..] : raw;
        }

        int qIdx = seg.IndexOfAny(new[] { '?', '#' });
        if (qIdx >= 0) seg = seg[..qIdx];

        try { seg = Uri.UnescapeDataString(seg); } catch { }
        seg = seg.Replace('_', ' ');

        var fullNorm = NormalizeTitle(seg);
        string stripped = seg;
        try
        {
            stripped = PrestigeSuffixRegex.Replace(stripped, "");
            stripped = QuestSuffixRegex.Replace(stripped, "");
        }
        catch (RegexMatchTimeoutException) { }
        var cleanNorm = NormalizeTitle(stripped);
        return (fullNorm, cleanNorm);
    }

    internal static string NormalizeTitle(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var raw = s;
        try { raw = SeasonTagSuffixRegex.Replace(raw, ""); }
        catch (RegexMatchTimeoutException) { }
        var clean = raw.ToLowerInvariant().Replace('ё', 'е');
        clean = clean.Replace("'", "").Replace("’", "").Replace("`", "");
        clean = Regex.Replace(clean, @"[^a-zа-я0-9\s]", " ", RegexOptions.None, RegexTimeout);
        clean = Regex.Replace(clean, @"\s+", " ", RegexOptions.None, RegexTimeout).Trim();
        if (clean.EndsWith(" untar control", StringComparison.Ordinal))
            clean = clean[..^" untar control".Length].Trim();
        return clean;
    }

    internal static string ClassifyHeader(IReadOnlyList<OcrLineBox> lines)
    {
        if (lines == null || lines.Count == 0) return "other";
        var joined = string.Join(" ", lines.Select(l => l.Text));
        return ClassifyHeader(joined);
    }

    private static bool IsTasksTabToken(string token)
    {
        if (string.IsNullOrEmpty(token)) return false;
        if (token is "задания" or "задачи" or "квесты" or "задании" or "tasks" or "quests")
            return true;
        // Handle common WinRT OCR confusions on Bahnschrift/Arial (e.g. "здддния", "3аддния")
        if (token.Length is >= 6 and <= 8)
        {
            var cyr = FoldToCyrillic(token).Replace('3', 'з');
            if (cyr.StartsWith('з') && (cyr.EndsWith("ия", StringComparison.Ordinal) || cyr.EndsWith("ий", StringComparison.Ordinal)) &&
                LevenshteinDistance(cyr, "задания") <= 2)
                return true;
        }
        return false;
    }

    private static int LevenshteinDistance(string a, string b)
    {
        var dp = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) dp[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            int prev = dp[0];
            dp[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int tmp = dp[j];
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                dp[j] = Math.Min(Math.Min(dp[j] + 1, dp[j - 1] + 1), prev + cost);
                prev = tmp;
            }
        }
        return dp[b.Length];
    }

    private static bool HeaderContainsTaskWord(string cyrFoldedNorm)
    {
        if (string.IsNullOrEmpty(cyrFoldedNorm)) return false;
        var tokens = cyrFoldedNorm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return tokens.Any(IsTasksTabToken) ||
               FoldToLatin(cyrFoldedNorm).Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(t => t is "tasks" or "quests");
    }

    private static bool HasFallbackQuestMatch(
        IReadOnlyList<OcrLineBox> lines,
        ScreenSyncTaskIndex index,
        int playerLevel)
    {
        if (lines == null || lines.Count == 0 || index.AllTasks.Count == 0)
            return false;

        foreach (var line in lines)
        {
            var norm = NormalizeTitle(line.Text);
            if (norm.Length < 7) continue;
            var (_, _, rem) = ExtractStatusFromText(norm);
            var cand = string.IsNullOrEmpty(rem) ? norm : rem;
            if (cand.Length < 7) continue;
            if (index.TraderAliasToId.ContainsKey(cand) || IgnoredMapColumnLabels.Contains(cand, StringComparer.Ordinal))
                continue;
            var outcome = MatchTaskTitle(cand, "", playerLevel, index);
            if (!outcome.Ambiguous && outcome.Entry != null)
                return true;
        }
        return false;
    }

    internal static string ClassifyHeader(string? text)
    {
        var norm = NormalizeTitle(text);
        if (string.IsNullOrEmpty(norm)) return "other";

        var cyrNorm = FoldToCyrillic(norm);
        var latNorm = FoldToLatin(norm);

        var tokens = new HashSet<string>(StringComparer.Ordinal);
        foreach (var src in new[] { norm, cyrNorm, latNorm })
        {
            foreach (var tok in src.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                tokens.Add(tok);
        }

        bool hasAny(params string[] words) => words.Any(w =>
            w.Contains(' ')
                ? norm.Contains(w, StringComparison.Ordinal) || cyrNorm.Contains(w, StringComparison.Ordinal) || latNorm.Contains(w, StringComparison.Ordinal)
                : tokens.Contains(w));

        bool hasTraderBuySell = hasAny("купить", "продать", "buy", "sell");
        bool hasTasks = tokens.Any(IsTasksTabToken);
        bool hasOverall = hasAny("общее", "overall");
        bool hasCharTabs = hasAny("снаряжение", "здоровье", "умения", "gear", "health", "skills");
        bool hasTaskColumns = hasAny("текущие", "выполненные", "статус", "торговец", "active", "completed", "status", "trader", "в процессе", "in progress");
        bool hasTraderName = BuiltInTraderAliases.Any(t => t.Aliases.Any(a =>
        {
            var na = NormalizeTitle(a);
            var ca = FoldToCyrillic(na);
            var la = FoldToLatin(na);
            return na.Contains(' ')
                ? norm.Contains(na, StringComparison.Ordinal) || cyrNorm.Contains(ca, StringComparison.Ordinal) || latNorm.Contains(la, StringComparison.Ordinal)
                : tokens.Contains(na) || tokens.Contains(ca) || tokens.Contains(la);
        }));

        if (hasTraderBuySell && hasTasks && !hasCharTabs)
            return "tasks_trader";

        if (hasTasks && hasTraderName && !hasCharTabs && !hasOverall)
            return "tasks_trader";

        if (hasTasks && hasTaskColumns)
            return "tasks_character";

        if (hasCharTabs && hasTaskColumns)
            return "tasks_character";

        if (hasOverall && !hasTraderBuySell)
            return "overall";

        if (hasTasks && hasCharTabs)
            return "tasks_character";

        if (hasAny("убежище", "hideout", "барахолка", "flea market"))
            return "other";

        return "other";
    }

    internal static int? ParseOverallLevelSplit(IReadOnlyList<OcrLineBox>? ruLines, IReadOnlyList<OcrLineBox>? enLines)
    {
        var lr = ruLines != null && ruLines.Count > 0 ? ParseOverallLevelLines(ruLines) : null;
        var le = enLines != null && enLines.Count > 0 ? ParseOverallLevelLines(enLines) : null;
        if (lr.HasValue && le.HasValue && lr.Value != le.Value) return null;
        return lr ?? le;
    }

    internal static int? ParseOverallLevelLines(IReadOnlyList<OcrLineBox> lines)
    {
        if (lines == null || lines.Count == 0) return null;
        // Group roughly by line Y so multi-column text doesn't scramble lines
        var ordered = lines.OrderBy(l => l.Bounds.Y).ThenBy(l => l.Bounds.X).Select(l => l.Text).ToList();
        return ParseOverallLevelText(string.Join("\n", ordered));
    }

    internal static int? ParseOverallLevelText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var rawLines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();

        var found = new HashSet<int>();

        static bool HasIgnoredContextBefore(string line, int matchIndex)
        {
            int start = Math.Max(0, matchIndex - 24);
            var pre = line.Substring(start, matchIndex - start).ToLowerInvariant().Replace('ё', 'е');
            return IgnoredLevelContextTokens.Any(tok => pre.Contains(tok, StringComparison.Ordinal)) ||
                   IgnoredLevelContextFuzzyRegex.IsMatch(pre);
        }

        static bool HasIgnoredContextWhole(string line)
        {
            var low = line.ToLowerInvariant().Replace('ё', 'е');
            return IgnoredLevelContextTokens.Any(tok => low.Contains(tok, StringComparison.Ordinal)) ||
                   IgnoredLevelContextFuzzyRegex.IsMatch(low);
        }

        for (int i = 0; i < rawLines.Count; i++)
        {
            var line = rawLines[i];
            var foldedLine = FoldToCyrillic(line.ToLowerInvariant().Replace('ё', 'е'));

            try
            {
                foreach (var candidateLine in foldedLine != line.ToLowerInvariant().Replace('ё', 'е')
                    ? new[] { line, foldedLine }
                    : new[] { line })
                {
                    foreach (Match m in OverallLevelAnchorRegex.Matches(candidateLine))
                    {
                        if (HasIgnoredContextBefore(candidateLine, m.Index)) continue;
                        if (int.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Integer,
                                System.Globalization.CultureInfo.InvariantCulture, out var v) && v is >= 1 and <= 79)
                        {
                            found.Add(v);
                        }
                    }

                    foreach (Match m in OverallLevelTrailingAnchorRegex.Matches(candidateLine))
                    {
                        if (HasIgnoredContextBefore(candidateLine, m.Index)) continue;
                        if (int.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Integer,
                                System.Globalization.CultureInfo.InvariantCulture, out var v) && v is >= 1 and <= 79)
                        {
                            found.Add(v);
                        }
                    }
                }
            }
            catch (RegexMatchTimeoutException) { }
        }

        // Fallback: number on standalone line directly adjacent to standalone "УРОВЕНЬ"/"LEVEL" line
        if (found.Count == 0)
        {
            for (int i = 0; i < rawLines.Count; i++)
            {
                try
                {
                    var fLabel = FoldToCyrillic(rawLines[i].ToLowerInvariant().Replace('ё', 'е'));
                    if ((!OnlyLevelLabelRegex.IsMatch(rawLines[i]) && !OnlyLevelLabelRegex.IsMatch(fLabel)) ||
                        HasIgnoredContextWhole(rawLines[i]) || HasIgnoredContextWhole(fLabel)) continue;
                    foreach (var adj in new[] { i - 1, i + 1 })
                    {
                        if (adj < 0 || adj >= rawLines.Count) continue;
                        var dm = OnlyDigitsRegex.Match(rawLines[adj]);
                        if (dm.Success && int.TryParse(dm.Groups[1].Value, System.Globalization.NumberStyles.Integer,
                                System.Globalization.CultureInfo.InvariantCulture, out var v) && v is >= 1 and <= 79)
                        {
                            found.Add(v);
                        }
                    }
                }
                catch (RegexMatchTimeoutException) { }
            }
        }

        return found.Count == 1 ? found.First() : null;
    }

    internal static TaskParseResult ParseTaskLines(
        IReadOnlyList<OcrLineBox> lines,
        double roiHeight,
        string traderIdFilter,
        int playerLevel,
        ScreenSyncTaskIndex index)
    {
        var v2 = ParseTaskLinesWithSuggestions(lines, roiHeight, traderIdFilter, playerLevel, index, minSuggestionLen: 4);
        return new TaskParseResult(v2.Matches, v2.SkippedAmbiguous);
    }

    internal static TaskParseResultV2 ParseTaskLinesSplit(
        IReadOnlyList<OcrLineBox>? ruLines,
        IReadOnlyList<OcrLineBox>? enLines,
        double roiHeight,
        string traderIdFilter,
        int playerLevel,
        ScreenSyncTaskIndex index,
        int minSuggestionLen = 4)
    {
        var rRu = ruLines != null && ruLines.Count > 0
            ? ParseTaskLinesWithSuggestions(ruLines, roiHeight, traderIdFilter, playerLevel, index, minSuggestionLen)
            : new TaskParseResultV2(new List<ParsedTaskMatch>(), new List<ParsedTaskSuggestion>(), 0);
        var rEn = enLines != null && enLines.Count > 0
            ? ParseTaskLinesWithSuggestions(enLines, roiHeight, traderIdFilter, playerLevel, index, minSuggestionLen)
            : new TaskParseResultV2(new List<ParsedTaskMatch>(), new List<ParsedTaskSuggestion>(), 0);

        if (rEn.Matches.Count > rRu.Matches.Count) return rEn;
        if (rRu.Matches.Count > rEn.Matches.Count) return rRu;
        return rEn.Suggestions.Count > rRu.Suggestions.Count ? rEn : rRu;
    }

    internal static TaskParseResultV2 ParseTaskLinesWithSuggestions(
        IReadOnlyList<OcrLineBox> lines,
        double roiHeight,
        string traderIdFilter,
        int playerLevel,
        ScreenSyncTaskIndex index,
        int minSuggestionLen = 4)
    {
        if (lines == null || lines.Count == 0 || index.AllTasks.Count == 0)
            return new TaskParseResultV2(new List<ParsedTaskMatch>(), new List<ParsedTaskSuggestion>(), 0);

        double yTol = Math.Max(4.0, 0.012 * Math.Max(100.0, roiHeight));
        var rows = new List<(double CenterY, double MinY, double MaxY, List<OcrLineBox> Segments)>();

        foreach (var line in lines.OrderBy(l => l.Bounds.Y + l.Bounds.H * 0.5).ThenBy(l => l.Bounds.X))
        {
            if (string.IsNullOrWhiteSpace(line.Text)) continue;
            double cy = line.Bounds.Y + line.Bounds.H * 0.5;
            int idx = -1;
            double bestDist = double.MaxValue;
            for (int i = 0; i < rows.Count; i++)
            {
                double d = Math.Abs(rows[i].CenterY - cy);
                if (d <= yTol && d < bestDist)
                {
                    bestDist = d;
                    idx = i;
                }
            }
            if (idx >= 0)
            {
                var r = rows[idx];
                r.Segments.Add(line);
                double nMin = Math.Min(r.MinY, line.Bounds.Y);
                double nMax = Math.Max(r.MaxY, line.Bounds.Y + line.Bounds.H);
                double nAvg = r.Segments.Average(s => s.Bounds.Y + s.Bounds.H * 0.5);
                rows[idx] = (nAvg, nMin, nMax, r.Segments);
            }
            else
            {
                rows.Add((cy, line.Bounds.Y, line.Bounds.Y + line.Bounds.H, new List<OcrLineBox> { line }));
            }
        }

        // Sort segments left-to-right within each row, and sort rows top-to-bottom
        rows = rows.OrderBy(r => r.CenterY).ToList();
        for (int i = 0; i < rows.Count; i++)
            rows[i].Segments.Sort((a, b) => a.Bounds.X.CompareTo(b.Bounds.X));

        // Pre-extract status info per row
        var rowInfos = new List<(double CenterY, double MinY, double MaxY, string Status, bool ExactStatus, bool IsStatusOnly, string TitleCandidate, string FirstSegCandidate, string RowTraderId)>();
        foreach (var row in rows)
        {
            var segNorms = row.Segments.Select(s => NormalizeTitle(s.Text)).Where(n => n.Length > 0).ToList();
            if (segNorms.Count == 0) continue;

            string status = "";
            bool exactStatus = false;
            bool isStatusOnly = false;
            string rowTraderId = traderIdFilter;
            var titleSegs = new List<string>(segNorms);

            // 1) Inspect separate segments from right to left for status keywords
            for (int si = titleSegs.Count - 1; si >= 0; si--)
            {
                var (st, ex, rem) = ExtractStatusFromText(titleSegs[si]);
                if (!string.IsNullOrEmpty(st))
                {
                    status = st;
                    exactStatus = ex;
                    if (string.IsNullOrEmpty(rem))
                    {
                        titleSegs.RemoveAt(si);
                        if (titleSegs.Count == 0) isStatusOnly = true;
                    }
                    else
                    {
                        titleSegs[si] = rem;
                    }
                    break;
                }
            }

            // 2) If still no status, inspect combined row text
            if (string.IsNullOrEmpty(status))
            {
                var combined = string.Join(" ", titleSegs);
                var (st, ex, rem) = ExtractStatusFromText(combined);
                if (!string.IsNullOrEmpty(st))
                {
                    status = st;
                    exactStatus = ex;
                    titleSegs.Clear();
                    if (!string.IsNullOrEmpty(rem)) titleSegs.Add(rem);
                    else isStatusOnly = true;
                }
            }

            // 3) Strip trailing trader / map metadata columns ONLY when another segment remains for the title
            while (titleSegs.Count >= 2)
            {
                var last = titleSegs[^1];
                if (index.TraderAliasToId.TryGetValue(last, out var foundTid))
                {
                    if (string.IsNullOrEmpty(rowTraderId)) rowTraderId = foundTid;
                    titleSegs.RemoveAt(titleSegs.Count - 1);
                    continue;
                }
                if (IgnoredMapColumnLabels.Contains(last, StringComparer.Ordinal))
                {
                    titleSegs.RemoveAt(titleSegs.Count - 1);
                    continue;
                }
                break;
            }

            var candidate = NormalizeTitle(string.Join(" ", titleSegs));
            var firstSeg = titleSegs.Count >= 2 ? NormalizeTitle(titleSegs[0]) : "";
            rowInfos.Add((row.CenterY, row.MinY, row.MaxY, status, exactStatus, isStatusOnly, candidate, firstSeg, rowTraderId));
        }

        double adjGapMax = Math.Max(16.0, 0.065 * Math.Max(100.0, roiHeight));
        var bestByTask = new Dictionary<string, ParsedTaskMatch>(StringComparer.Ordinal);
        var suggestionsByTask = new Dictionary<string, ParsedTaskSuggestion>(StringComparer.Ordinal);
        int skippedAmbiguous = 0;

        void TryAddSuggestion(string titleCand, string rowTraderId)
        {
            if (string.IsNullOrEmpty(titleCand) || titleCand.Length < minSuggestionLen)
                return;
            if (index.TraderAliasToId.ContainsKey(titleCand) || IgnoredMapColumnLabels.Contains(titleCand, StringComparer.Ordinal))
                return;
            var outcome = MatchTaskTitle(titleCand, rowTraderId, playerLevel, index);
            if (outcome.Ambiguous || outcome.Entry == null)
                return;
            var entry = outcome.Entry;
            if (bestByTask.ContainsKey(entry.TaskId))
                return;
            var sug = new ParsedTaskSuggestion(
                entry.TaskId,
                entry.Name,
                entry.TraderId,
                entry.MinLvl,
                outcome.ExactMatch,
                outcome.Score,
                titleCand);
            if (!suggestionsByTask.TryGetValue(entry.TaskId, out var prevSug) ||
                (sug.ExactMatch && !prevSug.ExactMatch) ||
                (sug.ExactMatch == prevSug.ExactMatch && sug.Score > prevSug.Score))
            {
                suggestionsByTask[entry.TaskId] = sug;
            }
        }

        for (int i = 0; i < rowInfos.Count; i++)
        {
            var r = rowInfos[i];
            if (r.IsStatusOnly || string.IsNullOrEmpty(r.TitleCandidate) || r.TitleCandidate.Length < 3)
                continue;

            string effectiveStatus = r.Status;
            bool effectiveExactStatus = r.ExactStatus;

            // Adjacent card line check (e.g. trader list card: title on line i, badge "В процессе"/"Выполнено"/"Доступно" on line i+1)
            if (string.IsNullOrEmpty(effectiveStatus) && i + 1 < rowInfos.Count)
            {
                var next = rowInfos[i + 1];
                double gap = next.MinY - r.MaxY;
                if (gap >= -yTol && gap <= adjGapMax && !string.IsNullOrEmpty(next.Status) && next.IsStatusOnly)
                {
                    effectiveStatus = next.Status;
                    effectiveExactStatus = next.ExactStatus;
                }
            }

            // Explicit ignore statuses ("available"/"locked"/"accept"/etc.) are never applied and never suggested
            if (effectiveStatus == "ignore")
                continue;

            // Rows without explicit status word go strictly to Suggestions (never auto-written to progress.json!)
            if (string.IsNullOrEmpty(effectiveStatus))
            {
                var before = suggestionsByTask.Count;
                TryAddSuggestion(r.TitleCandidate, r.RowTraderId);
                if (suggestionsByTask.Count == before && !string.IsNullOrEmpty(r.FirstSegCandidate) && r.FirstSegCandidate.Length >= 7)
                    TryAddSuggestion(r.FirstSegCandidate, r.RowTraderId);
                continue;
            }

            // Guard: never match a row if trader name/map alone leaked through
            if (index.TraderAliasToId.ContainsKey(r.TitleCandidate))
                continue;

            var matchOutcome = MatchTaskTitle(r.TitleCandidate, r.RowTraderId, playerLevel, index);
            if (matchOutcome.Ambiguous)
            {
                skippedAmbiguous++;
                continue;
            }
            if (matchOutcome.Entry == null)
            {
                // Fallback: left column title alone may still be offered as a suggestion when wide ROI included trailing text
                if (!string.IsNullOrEmpty(r.FirstSegCandidate) && r.FirstSegCandidate.Length >= 7)
                    TryAddSuggestion(r.FirstSegCandidate, r.RowTraderId);
                continue;
            }

            var entry = matchOutcome.Entry;
            var parsed = new ParsedTaskMatch(
                TaskId: entry.TaskId,
                Name: entry.Name,
                Status: effectiveStatus,
                ExactMatch: matchOutcome.ExactMatch,
                ExactStatus: effectiveExactStatus,
                Score: matchOutcome.Score,
                MatchedText: r.TitleCandidate);

            if (!bestByTask.TryGetValue(entry.TaskId, out var existing) ||
                (parsed.ExactMatch && !existing.ExactMatch) ||
                (parsed.ExactMatch == existing.ExactMatch && parsed.Score > existing.Score))
            {
                bestByTask[entry.TaskId] = parsed;
                suggestionsByTask.Remove(entry.TaskId);
            }
        }

        // Remove any suggestion that also received an explicit status match in the same frame
        foreach (var matchedId in bestByTask.Keys)
            suggestionsByTask.Remove(matchedId);

        return new TaskParseResultV2(bestByTask.Values.ToList(), suggestionsByTask.Values.ToList(), skippedAmbiguous);
    }

    private static (string Status, bool Exact, string Remainder) ExtractStatusFromText(string normText)
    {
        if (string.IsNullOrWhiteSpace(normText)) return ("", false, "");
        var padded = " " + normText + " ";

        foreach (var (phrase, status, exact) in StatusPhrases)
        {
            var needle = " " + phrase + " ";
            int pos = padded.IndexOf(needle, StringComparison.Ordinal);
            if (pos >= 0)
            {
                // Remove matched phrase while preserving the rest cleanly
                var rem = (padded[..pos] + " " + padded[(pos + needle.Length)..]).Trim();
                rem = Regex.Replace(rem, @"\s+", " ", RegexOptions.None, RegexTimeout).Trim();
                return (status, exact, rem);
            }
        }
        return ("", false, normText);
    }

    private static string DetectTraderIdFromLines(IReadOnlyList<OcrLineBox> lines, ScreenSyncTaskIndex index)
    {
        if (lines == null || lines.Count == 0) return "";
        var allNorm = NormalizeTitle(string.Join(" ", lines.Select(l => l.Text)));
        if (string.IsNullOrEmpty(allNorm)) return "";
        var padded = " " + allNorm + " ";
        var foundIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (alias, tid) in index.TraderAliasToId.OrderByDescending(kv => kv.Key.Length))
        {
            if (alias.Length < 3) continue;
            if (padded.Contains(" " + alias + " ", StringComparison.Ordinal))
                foundIds.Add(tid);
        }
        return foundIds.Count == 1 ? foundIds.First() : "";
    }

    internal static bool IsShortTitle(string norm) =>
        norm.Length <= 6 || (!norm.Contains(' ') && norm.Length <= 7);

    private sealed record TitleMatchOutcome(TaskIndexEntry? Entry, bool ExactMatch, double Score, bool Ambiguous);

    private static TitleMatchOutcome MatchTaskTitle(
        string candidateNorm,
        string traderIdFilter,
        int playerLevel,
        ScreenSyncTaskIndex index)
    {
        // 1) Exact RU or EN dictionary match
        var exactCandidates = new List<TaskIndexEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (index.ByRuExact.TryGetValue(candidateNorm, out var ruList))
        {
            foreach (var e in ruList)
                if (seen.Add(e.TaskId)) exactCandidates.Add(e);
        }
        if (index.ByEnExact.TryGetValue(candidateNorm, out var enList))
        {
            foreach (var e in enList)
                if (seen.Add(e.TaskId)) exactCandidates.Add(e);
        }

        if (exactCandidates.Count > 0)
            return DisambiguateCandidates(exactCandidates, traderIdFilter, playerLevel, exactMatch: true, score: 1.0);

        // Retry without OCR-misread leading circular icon glyph (e.g. "О Проба пера" -> "Проба пера")
        var glyphMatch = LeadingIconGlyphRegex.Match(candidateNorm);
        if (glyphMatch.Success)
        {
            var stripped = glyphMatch.Groups[1].Value.Trim();
            var retry = MatchTaskTitle(stripped, traderIdFilter, playerLevel, index);
            if (retry.Entry != null || retry.Ambiguous)
                return retry;
        }

        // Short titles: STRICT EXACT match only!
        if (IsShortTitle(candidateNorm))
            return new TitleMatchOutcome(null, false, 0, false);

        // 2) Homoglyph-folded exact check (handles mixed Cyrillic/Latin OCR confusions like "прoба пера")
        var cyrFold = FoldToCyrillic(candidateNorm);
        var latFold = FoldToLatin(candidateNorm);
        var foldCandidates = new List<TaskIndexEntry>();
        seen.Clear();
        if (cyrFold != candidateNorm && index.ByRuExact.TryGetValue(cyrFold, out var ruFold))
        {
            foreach (var e in ruFold)
                if (seen.Add(e.TaskId)) foldCandidates.Add(e);
        }
        if (latFold != candidateNorm && index.ByEnExact.TryGetValue(latFold, out var enFold))
        {
            foreach (var e in enFold)
                if (seen.Add(e.TaskId)) foldCandidates.Add(e);
        }
        if (foldCandidates.Count > 0)
            return DisambiguateCandidates(foldCandidates, traderIdFilter, playerLevel, exactMatch: false, score: 0.98);

        // 3) Strict fuzzy matching (>= 0.90 token similarity + digit & Roman numeral guards)
        var candDigits = ExtractDigitTokens(candidateNorm);
        var candRomans = ExtractRomanTokens(candidateNorm);
        var scored = new List<(TaskIndexEntry Entry, double Score)>();

        foreach (var entry in index.AllTasks)
        {
            if (!string.IsNullOrEmpty(traderIdFilter) && !string.Equals(entry.TraderId, traderIdFilter, StringComparison.Ordinal))
                continue;

            double bestForTask = 0;
            if (!string.IsNullOrEmpty(entry.RuNorm) && !IsShortTitle(entry.RuNorm))
            {
                var s = ComputeStrictTitleSimilarity(cyrFold, entry.RuNorm, candDigits, candRomans);
                if (s > bestForTask) bestForTask = s;
            }
            if (!string.IsNullOrEmpty(entry.EnFullNorm) && !IsShortTitle(entry.EnFullNorm))
            {
                var s = ComputeStrictTitleSimilarity(latFold, entry.EnFullNorm, candDigits, candRomans);
                if (s > bestForTask) bestForTask = s;
            }
            if (!string.IsNullOrEmpty(entry.EnCleanNorm) && entry.EnCleanNorm != entry.EnFullNorm && !IsShortTitle(entry.EnCleanNorm))
            {
                var s = ComputeStrictTitleSimilarity(latFold, entry.EnCleanNorm, candDigits, candRomans);
                if (s > bestForTask) bestForTask = s;
            }

            if (bestForTask >= 0.90)
                scored.Add((entry, bestForTask));
        }

        if (scored.Count == 0)
            return new TitleMatchOutcome(null, false, 0, false);

        double topScore = scored.Max(x => x.Score);
        var close = scored.Where(x => topScore - x.Score <= 0.025).Select(x => x.Entry).ToList();
        return DisambiguateCandidates(close, traderIdFilter, playerLevel, exactMatch: false, score: Math.Round(topScore, 4));
    }

    private static TitleMatchOutcome DisambiguateCandidates(
        List<TaskIndexEntry> candidates,
        string traderIdFilter,
        int playerLevel,
        bool exactMatch,
        double score)
    {
        var list = candidates;
        if (!string.IsNullOrEmpty(traderIdFilter))
        {
            list = list.Where(c => string.Equals(c.TraderId, traderIdFilter, StringComparison.Ordinal)).ToList();
            if (list.Count == 0)
                return new TitleMatchOutcome(null, false, 0, false);
        }

        // Never collapse Prestige / duplicate-title tasks from the same trader by minPlayerLevel
        bool allSameTitleAndTrader = list.Count > 1 && list.All(c =>
            string.Equals(c.TraderId, list[0].TraderId, StringComparison.Ordinal) &&
            string.Equals(c.RuNorm, list[0].RuNorm, StringComparison.Ordinal));

        if (!allSameTitleAndTrader && list.Count > 1 && playerLevel > 0)
        {
            var byLvl = list.Where(c => c.MinLvl <= playerLevel).ToList();
            if (byLvl.Count > 0)
                list = byLvl;
        }

        if (list.Count == 1)
            return new TitleMatchOutcome(list[0], exactMatch, score, false);

        return new TitleMatchOutcome(null, false, 0, Ambiguous: true);
    }

    private static double ComputeStrictTitleSimilarity(
        string cand,
        string target,
        List<string> candDigits,
        HashSet<string> candRomans)
    {
        if (cand == target) return 0.98;
        int minLen = Math.Min(cand.Length, target.Length);
        int maxLen = Math.Max(cand.Length, target.Length);
        if (maxLen == 0 || (double)minLen / maxLen < 0.72) return 0;

        // Guard against Part 1 vs Part 2 and Part I vs Part II
        var targDigits = ExtractDigitTokens(target);
        if (!candDigits.SequenceEqual(targDigits, StringComparer.Ordinal))
            return 0;

        var targRomans = ExtractRomanTokens(target);
        if (!candRomans.SetEquals(targRomans))
            return 0;

        var ta = cand.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var tb = target.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (ta.Length == 0 || tb.Length == 0) return 0;

        // Also disallow matching when token counts differ wildly
        if (Math.Abs(ta.Length - tb.Length) > 1) return 0;

        var usedB = new bool[tb.Length];
        double matchedWeight = 0;
        foreach (var wa in ta)
        {
            double bestTok = 0;
            int bestIdx = -1;
            for (int j = 0; j < tb.Length; j++)
            {
                if (usedB[j]) continue;
                var wb = tb[j];
                if (wa == wb)
                {
                    bestTok = 1.0;
                    bestIdx = j;
                    break;
                }
                if (ItemOcrService.HasDigitDifference(wa, wb)) continue;
                if (RomanTokens.Contains(wa) || RomanTokens.Contains(wb)) continue;
                if (wa.Length < 4 || wb.Length < 4) continue;

                int dist = Levenshtein(wa, wb);
                int maxTokLen = Math.Max(wa.Length, wb.Length);
                if (dist <= 1 || (maxTokLen >= 8 && dist <= 2))
                {
                    double sim = 1.0 - (double)dist / maxTokLen;
                    if (sim > bestTok)
                    {
                        bestTok = sim;
                        bestIdx = j;
                    }
                }
            }
            if (bestIdx >= 0 && bestTok >= 0.75)
            {
                usedB[bestIdx] = true;
                matchedWeight += bestTok;
            }
        }

        double tokSim = (2.0 * matchedWeight) / (ta.Length + tb.Length);
        if (tokSim < 0.90) return 0;

        double charSim = 1.0 - (double)Levenshtein(cand, target) / maxLen;
        if (charSim < 0.88) return 0;

        return tokSim;
    }

    private static List<string> ExtractDigitTokens(string norm)
    {
        var list = new List<string>();
        foreach (Match m in Regex.Matches(norm, @"\d+", RegexOptions.None, RegexTimeout))
            list.Add(m.Value);
        return list;
    }

    private static HashSet<string> ExtractRomanTokens(string norm)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tok in norm.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (RomanTokens.Contains(tok))
                set.Add(tok);
        }
        return set;
    }

    private static string FoldToCyrillic(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
            sb.Append(LatinToCyrHomoglyphs.TryGetValue(ch, out var mapped) ? mapped : ch);
        return sb.ToString();
    }

    private static string FoldToLatin(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
            sb.Append(CyrToLatinHomoglyphs.TryGetValue(ch, out var mapped) ? mapped : ch);
        return sb.ToString();
    }

    private static int Levenshtein(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var prev = new int[b.Length + 1];
        var curr = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(
                    Math.Min(curr[j - 1] + 1, prev[j] + 1),
                    prev[j - 1] + cost);
            }
            (prev, curr) = (curr, prev);
        }
        return prev[b.Length];
    }

    // ─────────────────────────── Screen Capture & Image Helpers ───────────────────────────

    private static string RefineActiveTabByBrightness(
        Bitmap rawBmp,
        IReadOnlyList<OcrLineBox> headerLines,
        double headerScale,
        string initialScreen)
    {
        if (headerLines == null || headerLines.Count == 0 || headerScale <= 0)
            return initialScreen;

        double SampleTabLuma(string[] tabWords)
        {
            double best = -1;
            foreach (var line in headerLines)
            {
                foreach (var w in line.Words)
                {
                    var wn = NormalizeTitle(w.Text);
                    if (!tabWords.Contains(wn, StringComparer.Ordinal)) continue;
                    int x = Math.Clamp((int)Math.Round(w.Bounds.X / headerScale) - 10, 0, rawBmp.Width - 1);
                    int y = Math.Clamp((int)Math.Round(w.Bounds.Y / headerScale) - 6, 0, rawBmp.Height - 1);
                    int ww = Math.Clamp((int)Math.Round(w.Bounds.W / headerScale) + 20, 4, rawBmp.Width - x);
                    int hh = Math.Clamp((int)Math.Round(w.Bounds.H / headerScale) + 12, 4, rawBmp.Height - y);
                    double avg = ComputeRegionAvgLuma(rawBmp, x, y, ww, hh);
                    if (avg > best) best = avg;
                }
            }
            return best;
        }

        if (initialScreen is "overall" or "tasks_character")
        {
            double overallLuma = SampleTabLuma(new[] { "общее", "overall" });
            double tasksLuma = SampleTabLuma(new[] { "задания", "tasks" });

            // Soft disambiguation only — never veto a correctly OCR'd header back to "other"
            if (overallLuma >= 0 && tasksLuma >= 0)
            {
                if (tasksLuma - overallLuma > 22)
                    return "tasks_character";
                if (overallLuma - tasksLuma > 22)
                    return "overall";
            }
        }

        return initialScreen;
    }

    private static double ComputeRegionAvgLuma(Bitmap bmp, int x, int y, int w, int h)
    {
        var rect = Rectangle.Intersect(new Rectangle(x, y, w, h), new Rectangle(0, 0, bmp.Width, bmp.Height));
        if (rect.Width <= 0 || rect.Height <= 0) return -1;

        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            long sum = 0;
            long count = 0;
            int stride = data.Stride;
            var row = new byte[rect.Width * 4];
            for (int ry = 0; ry < rect.Height; ry += 2)
            {
                Marshal.Copy(data.Scan0 + ry * stride, row, 0, row.Length);
                for (int rx = 0; rx < rect.Width; rx += 2)
                {
                    int off = rx * 4;
                    int b = row[off];
                    int g = row[off + 1];
                    int r = row[off + 2];
                    sum += (r * 299 + g * 587 + b * 114) / 1000;
                    count++;
                }
            }
            return count > 0 ? (double)sum / count : -1;
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    private Bitmap CaptureIntoReusableBitmap(Rectangle rect)
    {
        if (_captureBmp == null || _captureBmp.Width != rect.Width || _captureBmp.Height != rect.Height)
        {
            _captureBmp?.Dispose();
            _captureBmp = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
            _prevSig = null;
        }

        using var g = Graphics.FromImage(_captureBmp);
        g.CopyFromScreen(rect.Left, rect.Top, 0, 0, new Size(rect.Width, rect.Height), CopyPixelOperation.SourceCopy);
        return _captureBmp;
    }

    private static FrameSignature ComputeSignature(Bitmap bmp, byte[]? prev)
    {
        var sig = new byte[SigLength];
        var lockRect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(lockRect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        double sum = 0;
        byte maxLuma = 0;
        try
        {
            int stride = data.Stride;
            var row = new byte[bmp.Width * 4];
            for (int sy = 0; sy < SigHeight; sy++)
            {
                int y = Math.Min(bmp.Height - 1, (int)((sy + 0.5) * bmp.Height / SigHeight));
                Marshal.Copy(data.Scan0 + y * stride, row, 0, row.Length);
                int rowOut = sy * SigWidth;
                for (int sx = 0; sx < SigWidth; sx++)
                {
                    int x = Math.Min(bmp.Width - 1, (int)((sx + 0.5) * bmp.Width / SigWidth));
                    int off = x * 4;
                    int b = row[off];
                    int g = row[off + 1];
                    int r = row[off + 2];
                    byte luma = (byte)((r * 299 + g * 587 + b * 114) / 1000);
                    sig[rowOut + sx] = luma;
                    sum += luma;
                    if (luma > maxLuma) maxLuma = luma;
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }

        double mad = 255;
        double changedRatio = 1.0;
        if (prev != null && prev.Length == SigLength)
        {
            long diffSum = 0;
            int changed = 0;
            for (int i = 0; i < SigLength; i++)
            {
                int d = Math.Abs(sig[i] - prev[i]);
                diffSum += d;
                if (d > 10) changed++;
            }
            mad = (double)diffSum / SigLength;
            changedRatio = (double)changed / SigLength;
        }

        return new FrameSignature(sig, sum / SigLength, maxLuma, mad, changedRatio);
    }

    private static Bitmap CropRoi(Bitmap src, double nx, double ny, double nw, double nh, double scale, double contrast)
    {
        int sx = Math.Clamp((int)Math.Floor(nx * src.Width), 0, src.Width - 1);
        int sy = Math.Clamp((int)Math.Floor(ny * src.Height), 0, src.Height - 1);
        int sw = Math.Clamp((int)Math.Ceiling(nw * src.Width), 1, src.Width - sx);
        int sh = Math.Clamp((int)Math.Ceiling(nh * src.Height), 1, src.Height - sy);

        int dw = Math.Clamp((int)Math.Round(sw * scale), 1, 3200);
        int dh = Math.Clamp((int)Math.Round(sh * scale), 1, 2400);

        var dst = new Bitmap(dw, dh, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(src, new Rectangle(0, 0, dw, dh), new Rectangle(sx, sy, sw, sh), GraphicsUnit.Pixel);
        }

        if (Math.Abs(contrast - 1.0) > 0.001)
            ApplyGrayscaleContrast(dst, contrast);
        return dst;
    }

    private static void ApplyGrayscaleContrast(Bitmap bmp, double contrast)
    {
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int bytes = Math.Abs(data.Stride) * bmp.Height;
            var buf = new byte[bytes];
            Marshal.Copy(data.Scan0, buf, 0, bytes);
            int stride = data.Stride;

            for (int y = 0; y < bmp.Height; y++)
            {
                int rowStart = y * stride;
                for (int x = 0; x < bmp.Width; x++)
                {
                    int off = rowStart + x * 4;
                    double luma = buf[off + 2] * 0.299 + buf[off + 1] * 0.587 + buf[off] * 0.114;
                    int v = (int)Math.Round((luma - 128.0) * contrast + 128.0);
                    if (v < 0) v = 0;
                    else if (v > 255) v = 255;
                    byte bv = (byte)v;
                    buf[off] = bv;
                    buf[off + 1] = bv;
                    buf[off + 2] = bv;
                    buf[off + 3] = 255;
                }
            }

            Marshal.Copy(buf, 0, data.Scan0, bytes);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    // ─────────────────────────── BattlEye-Safe user32.dll Window Detection ───────────────────────────

    internal static bool IsEftForegroundWindow(out Rectangle contentRect) =>
        IsEftForegroundWindow(out contentRect, out _);

    internal static bool IsEftForegroundWindow(out Rectangle contentRect, out Rectangle fullClientRect)
    {
        contentRect = Rectangle.Empty;
        fullClientRect = Rectangle.Empty;
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return false;
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return false;

            var clsSb = new StringBuilder(128);
            if (GetClassName(hwnd, clsSb, clsSb.Capacity) <= 0) return false;
            if (!string.Equals(clsSb.ToString(), "UnityWndClass", StringComparison.Ordinal))
                return false;

            var titleSb = new StringBuilder(256);
            GetWindowText(hwnd, titleSb, titleSb.Capacity);
            var title = titleSb.ToString().Trim();
            bool matched =
                string.Equals(title, "EscapeFromTarkov", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(title, "Escape from Tarkov", StringComparison.OrdinalIgnoreCase) ||
                title.StartsWith("Escape from Tarkov", StringComparison.OrdinalIgnoreCase) ||
                title.StartsWith("EscapeFromTarkov", StringComparison.OrdinalIgnoreCase);

            if (!matched)
            {
                // BattlEye-safe fallback: ProcessName check only (never opens Process.Handle or memory)
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid != 0 && pid <= int.MaxValue)
                {
                    try
                    {
                        using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
                        matched = string.Equals(proc.ProcessName, "EscapeFromTarkov", StringComparison.OrdinalIgnoreCase);
                    }
                    catch { }
                }
            }

            if (!matched)
                return false;

            if (!GetClientRect(hwnd, out var clientRect)) return false;
            int winW = clientRect.Right - clientRect.Left;
            int winH = clientRect.Bottom - clientRect.Top;
            if (winW < MinClientWidth || winH < MinClientHeight) return false;

            var topLeft = new POINT { X = clientRect.Left, Y = clientRect.Top };
            if (!ClientToScreen(hwnd, ref topLeft)) return false;

            // Virtual 16:9 centered content rectangle (handles ultrawide 21:9 & standard 16:9/16:10)
            int contentW = Math.Min(winW, (int)Math.Round(winH * 16.0 / 9.0));
            int contentX = topLeft.X + (winW - contentW) / 2;
            var rawRect = new Rectangle(contentX, topLeft.Y, contentW, winH);

            var clamped = Rectangle.Intersect(rawRect, System.Windows.Forms.SystemInformation.VirtualScreen);
            if (clamped.Width < MinClientWidth || clamped.Height < MinClientHeight) return false;

            var rawFull = new Rectangle(topLeft.X, topLeft.Y, winW, winH);
            fullClientRect = Rectangle.Intersect(rawFull, System.Windows.Forms.SystemInformation.VirtualScreen);
            contentRect = clamped;
            return true;
        }
        catch
        {
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}
