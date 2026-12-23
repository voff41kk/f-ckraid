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
    ScreenSyncLastStats LastStats);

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

public sealed class ScreenSyncService : IDisposable
{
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
    private bool _lastEftForeground;
    private ScreenSyncLastStats _lastStats = new(0, 0, 0, false);
    private ScreenSyncStateDto? _lastEmittedState;
    private UndoBatch? _undoBatch;

    private int? _pendingLevelValue;
    private DateTime _pendingLevelUntilUtc = DateTime.MinValue;
    private readonly Dictionary<(string taskId, string status), int> _pendingTaskConfirms = new();
    private string _lastTasksMode = "";

    private string _loadedMode = "";
    private DateTime _loadedTasksWriteUtc = DateTime.MinValue;
    private DateTime _loadedTradersWriteUtc = DateTime.MinValue;
    private ScreenSyncTaskIndex _index = new();

    public event Action<ScreenSyncStateDto>? StateChanged;
    public event Action<ScreenSyncAppliedDto>? BatchApplied;
    public event Action<ScreenSyncManualResultDto>? ManualScanFinished;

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
                _reason = "Windows OCR недоступен (установите языковые пакеты ru/en)";
            }
            else if (!_settings.Current.AutoScreenSyncEnabled)
            {
                _status = "disabled";
                _reason = "Автосинхронизация с экрана выключена";
            }
            else
            {
                _status = "waiting_eft";
                _reason = "Ожидание активного окна Escape from Tarkov";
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
                ItemOcrService.IsOcrAvailable ? "Автосинхронизация с экрана выключена" : "Windows OCR недоступен",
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

    public void Invalidate(string? mode = null)
    {
        lock (_indexLock)
        {
            if (string.IsNullOrEmpty(mode) || string.Equals(_loadedMode, mode, StringComparison.OrdinalIgnoreCase))
            {
                _loadedMode = "";
                _loadedTasksWriteUtc = DateTime.MinValue;
                _loadedTradersWriteUtc = DateTime.MinValue;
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
            LastStats: _lastStats);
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
        a.OcrLanguages.SequenceEqual(b.OcrLanguages, StringComparer.Ordinal);

    private void ClearPendingConfirmations()
    {
        lock (_stateLock)
        {
            _pendingLevelValue = null;
            _pendingLevelUntilUtc = DateTime.MinValue;
            _pendingTaskConfirms.Clear();
        }
    }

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
                    UpdateStatus("no_ocr", "Windows OCR недоступен (установите языковой пакет ru/en)", eftForeground: false);
                    nextDelayMs = 3000;
                }
                else if (!_settings.Current.AutoScreenSyncEnabled)
                {
                    UpdateStatus("disabled", "Автосинхронизация с экрана выключена", eftForeground: IsEftForegroundWindow(out _));
                    nextDelayMs = 3000;
                }
                else if (_logWatcher.IsInRaid)
                {
                    ClearPendingConfirmations();
                    UpdateStatus("paused_raid", "Пауза во время рейда", eftForeground: IsEftForegroundWindow(out _));
                    nextDelayMs = 3000;
                }
                else if (!IsEftForegroundWindow(out var rect))
                {
                    UpdateStatus("waiting_eft", "Ожидание активного окна Escape from Tarkov", eftForeground: false);
                    nextDelayMs = 3000;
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

            if (!IsEftForegroundWindow(out var rect))
            {
                UpdateStatus("waiting_eft", "Окно Escape from Tarkov не активно на экране", eftForeground: false);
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
                    _reason = "Чёрный кадр — включите режим «Без рамки» (Borderless) в EFT";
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

        // Idle skip when frame did not meaningfully change
        if (!bypassIdenticalSkip && _prevSig != null && sig.DiffMad < 2.0 && sig.ChangedRatio < 0.04)
        {
            UpdateStatus("watching", "Ожидание изменений на экране EFT", eftForeground: true);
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

        // Abort if disabled mid-way (for auto scans) or entered raid
        if (_logWatcher.IsInRaid || (!isManual && !_settings.Current.AutoScreenSyncEnabled))
        {
            return new ScanPassOutcome(
                CooldownMs: 3000,
                ManualResult: new ScreenSyncManualResultDto(false, "", "Сканирование приостановлено", false));
        }

        UpdateStatus("scanning", "Распознавание экрана меню EFT...", eftForeground: true);

        // 1) Fast header-strip OCR (ny: 0.00..0.15)
        double headerScale = bmp.Height < 900 ? 1.5 : 1.0;
        if (bmp.Height * 0.15 * headerScale < 110) headerScale = Math.Min(2.0, 130.0 / Math.Max(1.0, bmp.Height * 0.15));

        List<OcrLineBox> headerLines;
        using (var headerRoi = CropRoi(bmp, 0.00, 0.00, 1.00, 0.15, headerScale, contrast: 1.35))
        {
            headerLines = await ItemOcrService.RecognizeLinesAsync(headerRoi, runRu: true, runEn: true).ConfigureAwait(false);
        }

        var screen = ClassifyHeader(headerLines);
        if (screen is "overall" or "tasks_character" or "tasks_trader")
        {
            // Disambiguate active tab using true un-boosted UI tab fill brightness when tabs share the header bar
            screen = RefineActiveTabByBrightness(bmp, headerLines, headerScale, screen);
        }

        var scanUtc = DateTime.UtcNow.ToString("o");
        lock (_stateLock)
        {
            _lastScreen = screen;
            _lastScanUtc = scanUtc;
        }

        if (screen == "other")
        {
            ClearPendingConfirmations();
            UpdateStatus("watching", "Экран меню не содержит уровень или задания", eftForeground: true);
            return new ScanPassOutcome(
                CooldownMs: isManual ? 1200 : 2200,
                ManualResult: new ScreenSyncManualResultDto(
                    Ok: false,
                    Screen: "other",
                    Message: "Откройте экран «Персонаж → Общее», «Персонаж → Задания» или вкладку «Задания» у торговца",
                    BlackFrame: false));
        }

        var mode = _settings.Current.GameMode is "regular" or "pve" or "pvp-season"
            ? _settings.Current.GameMode
            : "regular";

        // 2) Dispatch screen-specific body ROI OCR
        if (screen == "overall")
        {
            ClearPendingTaskConfirms();
            if (!_settings.Current.ScreenSyncLevel)
            {
                UpdateStatus("watching", "Распознавание уровня выключено", eftForeground: true);
                return new ScanPassOutcome(
                    CooldownMs: 2200,
                    ManualResult: new ScreenSyncManualResultDto(true, "overall", "Распознавание уровня выключено в настройках", false));
            }

            return await HandleOverallScreenAsync(bmp, mode, isManual).ConfigureAwait(false);
        }

        if (screen is "tasks_character" or "tasks_trader")
        {
            ClearPendingLevelConfirm();
            if (!_settings.Current.ScreenSyncQuests)
            {
                UpdateStatus("watching", "Распознавание заданий выключено", eftForeground: true);
                return new ScanPassOutcome(
                    CooldownMs: 1200,
                    ManualResult: new ScreenSyncManualResultDto(true, screen, "Распознавание заданий выключено в настройках", false));
            }

            return await HandleTasksScreenAsync(bmp, screen, mode, headerLines, isManual).ConfigureAwait(false);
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

    private async Task<ScanPassOutcome> HandleOverallScreenAsync(Bitmap bmp, string mode, bool isManual)
    {
        double roiScale = bmp.Height < 1000 ? 2.0 : 1.5;

        int? lvlA;
        using (var roiA = CropRoi(bmp, 0.02, 0.14, 0.46, 0.41, roiScale, contrast: 1.35))
        {
            var linesA = await ItemOcrService.RecognizeLinesAsync(roiA, runRu: true, runEn: true).ConfigureAwait(false);
            lvlA = ParseOverallLevelLines(linesA);
        }

        int? lvlB;
        using (var roiB = CropRoi(bmp, 0.02, 0.14, 0.46, 0.41, roiScale, contrast: 1.75))
        {
            var linesB = await ItemOcrService.RecognizeLinesAsync(roiB, runRu: true, runEn: true).ConfigureAwait(false);
            lvlB = ParseOverallLevelLines(linesB);
        }

        if (!lvlA.HasValue || !lvlB.HasValue || lvlA.Value != lvlB.Value)
        {
            ClearPendingLevelConfirm();
            UpdateStatus("watching", "Уровень ЧВК не распознан уверенно", eftForeground: true);
            return new ScanPassOutcome(
                CooldownMs: 2200,
                ManualResult: new ScreenSyncManualResultDto(
                    Ok: false, Screen: "overall",
                    Message: "Не удалось уверенно считать уровень ЧВК на экране «Общее»", BlackFrame: false));
        }

        int detectedLevel = lvlA.Value;
        int oldLevel = _settings.Current.PlayerLevel;
        if (detectedLevel == oldLevel)
        {
            ClearPendingLevelConfirm();
            UpdateStatus("watching", $"Уровень ЧВК актуален ({detectedLevel})", eftForeground: true);
            return new ScanPassOutcome(
                CooldownMs: 2200,
                ManualResult: new ScreenSyncManualResultDto(
                    Ok: true, Screen: "overall", Message: $"Уровень ЧВК уже актуален: {detectedLevel}", BlackFrame: false));
        }

        bool suspicious = Math.Abs(detectedLevel - oldLevel) > 15 || detectedLevel < oldLevel;
        if (suspicious)
        {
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
                UpdateStatus("watching", $"Проверка уровня {detectedLevel} (повторное чтение...)", eftForeground: true);
                return new ScanPassOutcome(
                    CooldownMs: 1500,
                    ManualResult: new ScreenSyncManualResultDto(
                        Ok: true, Screen: "overall",
                        Message: $"Резкое изменение уровня ({oldLevel} → {detectedLevel}). Нажмите «Сканировать сейчас» ещё раз для подтверждения",
                        BlackFrame: false));
            }
        }
        else
        {
            ClearPendingLevelConfirm();
        }

        if (_logWatcher.IsInRaid || (!isManual && !_settings.Current.AutoScreenSyncEnabled))
        {
            return new ScanPassOutcome(3000, new ScreenSyncManualResultDto(false, "overall", "Синхронизация остановлена", false));
        }

        // Never overwrite Nickname!
        _settings.Update(s => s.PlayerLevel = Math.Clamp(detectedLevel, 1, 79));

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

        UpdateStatus("watching", summary, eftForeground: true);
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

        return new ScanPassOutcome(
            CooldownMs: 2200,
            ManualResult: new ScreenSyncManualResultDto(true, "overall", summary, false));
    }

    private async Task<ScanPassOutcome> HandleTasksScreenAsync(
        Bitmap bmp,
        string screen,
        string mode,
        IReadOnlyList<OcrLineBox> headerLines,
        bool isManual)
    {
        var index = EnsureIndexLoaded(mode);
        if (index.AllTasks.Count == 0)
        {
            UpdateStatus("watching", "Кэш заданий ещё не загружен — нажмите «Обновить данные»", eftForeground: true);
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
                using var traderRoi = CropRoi(bmp, 0.02, 0.02, 0.48, 0.12, tScale, contrast: 1.35);
                var traderLines = await ItemOcrService.RecognizeLinesAsync(traderRoi, runRu: true, runEn: true).ConfigureAwait(false);
                traderIdFilter = DetectTraderIdFromLines(traderLines, index);
            }
        }

        double bodyScale = bmp.Height < 1000 ? 1.5 : 1.2;
        double nx = screen == "tasks_trader" ? 0.02 : 0.03;
        double ny = screen == "tasks_trader" ? 0.14 : 0.13;
        double nw = screen == "tasks_trader" ? 0.36 : 0.75;
        double nh = screen == "tasks_trader" ? 0.78 : 0.79;

        List<OcrLineBox> bodyLines;
        double roiHeight;
        using (var bodyRoi = CropRoi(bmp, nx, ny, nw, nh, bodyScale, contrast: 1.40))
        {
            roiHeight = bodyRoi.Height;
            bodyLines = await ItemOcrService.RecognizeLinesAsync(bodyRoi, runRu: true, runEn: true).ConfigureAwait(false);
        }

        var parseRes = ParseTaskLines(bodyLines, roiHeight, traderIdFilter, _settings.Current.PlayerLevel, index);
        var currentSnap = _progress.GetMode(mode);

        var candidatesToApply = new List<(ParsedTaskMatch Match, string PrevStatus)>();
        var seenConfirmKeys = new HashSet<(string taskId, string status)>();
        bool waitingConfirm = false;

        lock (_stateLock)
        {
            foreach (var match in parseRes.Matches)
            {
                var prev = GetCurrentTaskStatus(currentSnap, match.TaskId);
                if (!IsAllowedTransition(prev, match.Status))
                    continue;

                bool needsConfirm =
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

        if (_logWatcher.IsInRaid || (!isManual && !_settings.Current.AutoScreenSyncEnabled))
        {
            return new ScanPassOutcome(3000, new ScreenSyncManualResultDto(false, screen, "Синхронизация остановлена", false));
        }

        if (candidatesToApply.Count == 0)
        {
            string msg = waitingConfirm
                ? "Найдены задания — повторная проверка на следующем кадре"
                : (parseRes.Matches.Count > 0
                    ? $"Актуально: распознано заданий {parseRes.Matches.Count}, новых изменений нет"
                    : "На экране не найдены однозначные задания со статусом");
            if (parseRes.SkippedAmbiguous > 0)
                msg += $" (пропущено неоднозначных: {parseRes.SkippedAmbiguous})";

            UpdateStatus("watching", msg, eftForeground: true);
            return new ScanPassOutcome(
                CooldownMs: waitingConfirm ? 1200 : 1000,
                ManualResult: new ScreenSyncManualResultDto(
                    Ok: parseRes.Matches.Count > 0,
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
            UpdateStatus("watching", "Изменений статусов квестов нет", eftForeground: true);
            return new ScanPassOutcome(
                CooldownMs: 1000,
                ManualResult: new ScreenSyncManualResultDto(true, screen, "Новых изменений нет", false));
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
        if (parseRes.SkippedAmbiguous > 0)
            summary += $" (пропущено: {parseRes.SkippedAmbiguous})";

        var batchId = Guid.NewGuid().ToString("N");
        var stats = new ScreenSyncLastStats(addedActive, completed, failed, LevelChanged: false);
        var curLevel = _settings.Current.PlayerLevel;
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

        UpdateStatus("watching", summary, eftForeground: true);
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

        lock (_indexLock)
        {
            if (_loadedMode == safeMode &&
                _index.AllTasks.Count > 0 &&
                tasksTs == _loadedTasksWriteUtc &&
                tradersTs == _loadedTradersWriteUtc)
            {
                return _index;
            }

            string? tasksJson = null;
            string? tradersJson = null;
            try
            {
                if (File.Exists(tasksPath)) tasksJson = File.ReadAllText(tasksPath);
                if (File.Exists(tradersPath)) tradersJson = File.ReadAllText(tradersPath);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ScreenSyncService index read failed: {ex.Message}");
            }

            _index = BuildTaskIndex(tasksJson, tradersJson);
            _loadedMode = safeMode;
            _loadedTasksWriteUtc = tasksTs;
            _loadedTradersWriteUtc = tradersTs;
            return _index;
        }
    }

    internal static ScreenSyncTaskIndex BuildTaskIndex(string? tasksJson, string? tradersJson)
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
        var clean = s.ToLowerInvariant().Replace('ё', 'е');
        clean = clean.Replace("'", "").Replace("’", "").Replace("`", "");
        clean = Regex.Replace(clean, @"[^a-zа-я0-9\s]", " ", RegexOptions.None, RegexTimeout);
        clean = Regex.Replace(clean, @"\s+", " ", RegexOptions.None, RegexTimeout).Trim();
        return clean;
    }

    internal static string ClassifyHeader(IReadOnlyList<OcrLineBox> lines)
    {
        if (lines == null || lines.Count == 0) return "other";
        var joined = string.Join(" ", lines.Select(l => l.Text));
        return ClassifyHeader(joined);
    }

    internal static string ClassifyHeader(string? text)
    {
        var norm = NormalizeTitle(text);
        if (string.IsNullOrEmpty(norm)) return "other";

        var tokens = new HashSet<string>(norm.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
        bool hasAny(params string[] words) => words.Any(w => w.Contains(' ') ? norm.Contains(w, StringComparison.Ordinal) : tokens.Contains(w));

        bool hasTraderBuySell = hasAny("купить", "продать", "buy", "sell");
        bool hasTasks = hasAny("задания", "задачи", "квесты", "tasks", "quests");
        bool hasOverall = hasAny("общее", "overall");
        bool hasCharTabs = hasAny("снаряжение", "здоровье", "умения", "gear", "health", "skills");
        bool hasTaskColumns = hasAny("текущие", "выполненные", "статус", "торговец", "active", "completed", "status", "trader", "в процессе", "in progress");
        bool hasTraderName = BuiltInTraderAliases.Any(t => t.Aliases.Any(a =>
        {
            var na = NormalizeTitle(a);
            return na.Contains(' ') ? norm.Contains(na, StringComparison.Ordinal) : tokens.Contains(na);
        }));

        if (hasTraderBuySell && hasTasks && !hasCharTabs)
            return "tasks_trader";

        if (hasTasks && hasTraderName && !hasCharTabs && !hasOverall)
            return "tasks_trader";

        if (hasTasks && hasTaskColumns)
            return "tasks_character";

        if (hasOverall && !hasTraderBuySell)
            return "overall";

        if (hasAny("убежище", "hideout", "барахолка", "flea market"))
            return "other";

        return "other";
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
            return IgnoredLevelContextTokens.Any(tok => pre.Contains(tok, StringComparison.Ordinal));
        }

        static bool HasIgnoredContextWhole(string line)
        {
            var low = line.ToLowerInvariant().Replace('ё', 'е');
            return IgnoredLevelContextTokens.Any(tok => low.Contains(tok, StringComparison.Ordinal));
        }

        for (int i = 0; i < rawLines.Count; i++)
        {
            var line = rawLines[i];

            try
            {
                foreach (Match m in OverallLevelAnchorRegex.Matches(line))
                {
                    if (HasIgnoredContextBefore(line, m.Index)) continue;
                    if (int.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Integer,
                            System.Globalization.CultureInfo.InvariantCulture, out var v) && v is >= 1 and <= 79)
                    {
                        found.Add(v);
                    }
                }

                foreach (Match m in OverallLevelTrailingAnchorRegex.Matches(line))
                {
                    if (HasIgnoredContextBefore(line, m.Index)) continue;
                    if (int.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Integer,
                            System.Globalization.CultureInfo.InvariantCulture, out var v) && v is >= 1 and <= 79)
                    {
                        found.Add(v);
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
                    if (!OnlyLevelLabelRegex.IsMatch(rawLines[i]) || HasIgnoredContextWhole(rawLines[i])) continue;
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
        if (lines == null || lines.Count == 0 || index.AllTasks.Count == 0)
            return new TaskParseResult(new List<ParsedTaskMatch>(), 0);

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
        var rowInfos = new List<(double CenterY, double MinY, double MaxY, string Status, bool ExactStatus, bool IsStatusOnly, string TitleCandidate, string RowTraderId)>();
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
            rowInfos.Add((row.CenterY, row.MinY, row.MaxY, status, exactStatus, isStatusOnly, candidate, rowTraderId));
        }

        double adjGapMax = Math.Max(16.0, 0.065 * Math.Max(100.0, roiHeight));
        var bestByTask = new Dictionary<string, ParsedTaskMatch>(StringComparer.Ordinal);
        int skippedAmbiguous = 0;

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

            // STRICT: ignore rows without status OR with "available"/"locked"/"accept"/etc.
            if (string.IsNullOrEmpty(effectiveStatus) || effectiveStatus == "ignore")
                continue;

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
                continue;

            var entry = matchOutcome.Entry;
            var parsed = new ParsedTaskMatch(
                TaskId: entry.TaskId,
                Name: entry.Name,
                Status: effectiveStatus,
                ExactMatch: matchOutcome.ExactMatch,
                ExactStatus: effectiveExactStatus,
                Score: matchOutcome.Score,
                MatchedText: r.TitleCandidate);

            // Conflict resolution within the same frame: prefer complete > failed > active only?
            // Actually prefer higher match quality (exact > score); never duplicate taskId in output.
            if (!bestByTask.TryGetValue(entry.TaskId, out var existing) ||
                (parsed.ExactMatch && !existing.ExactMatch) ||
                (parsed.ExactMatch == existing.ExactMatch && parsed.Score > existing.Score))
            {
                bestByTask[entry.TaskId] = parsed;
            }
        }

        return new TaskParseResult(bestByTask.Values.ToList(), skippedAmbiguous);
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

        if (list.Count > 1 && playerLevel > 0)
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
            double otherCharLuma = SampleTabLuma(new[] { "снаряжение", "здоровье", "умения", "карта", "gear", "health", "skills", "map" });

            if (overallLuma >= 0 && tasksLuma >= 0)
            {
                double maxTab = Math.Max(overallLuma, Math.Max(tasksLuma, otherCharLuma));
                if (otherCharLuma >= maxTab && otherCharLuma - Math.Max(overallLuma, tasksLuma) > 18)
                    return "other";
                if (tasksLuma - overallLuma > 18 && tasksLuma >= otherCharLuma)
                    return "tasks_character";
                if (overallLuma - tasksLuma > 18 && overallLuma >= otherCharLuma)
                    return "overall";
            }
        }
        else if (initialScreen == "tasks_trader")
        {
            double tasksLuma = SampleTabLuma(new[] { "задания", "tasks" });
            double buySellLuma = SampleTabLuma(new[] { "купить", "продать", "buy", "sell" });
            if (tasksLuma >= 0 && buySellLuma >= 0 && buySellLuma - tasksLuma > 18)
                return "other";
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

    private static bool IsEftForegroundWindow(out Rectangle contentRect)
    {
        contentRect = Rectangle.Empty;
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
            if (GetWindowText(hwnd, titleSb, titleSb.Capacity) <= 0) return false;
            var title = titleSb.ToString().Trim();
            if (!string.Equals(title, "EscapeFromTarkov", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(title, "Escape from Tarkov", StringComparison.OrdinalIgnoreCase))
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
}
