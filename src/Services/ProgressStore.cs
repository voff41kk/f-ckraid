using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace RaidCommand.Services;

public sealed class WeaponPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string WeaponId { get; set; } = "";
    public Dictionary<string, string> Equipped { get; set; } = new();
    public string Note { get; set; } = "";
    public string UpdatedAt { get; set; } = "";

    public WeaponPreset Clone() => new()
    {
        Id = Id ?? "",
        Name = Name ?? "",
        WeaponId = WeaponId ?? "",
        Equipped = Equipped != null ? new Dictionary<string, string>(Equipped) : new(),
        Note = Note ?? "",
        UpdatedAt = UpdatedAt ?? ""
    };
}

public sealed class RaidLogEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Map { get; set; } = "";
    public string MapName { get; set; } = "";
    public string StartedUtc { get; set; } = "";
    public string EndedUtc { get; set; } = "";
    public int DurationSec { get; set; }
    public string Outcome { get; set; } = "";
    public string Insured { get; set; } = "";
    public string InsuranceExpiresUtc { get; set; } = "";
    public bool InsuranceClaimed { get; set; }
    public string Note { get; set; } = "";

    public RaidLogEntry Clone() => new()
    {
        Id = Id ?? "",
        Map = Map ?? "",
        MapName = MapName ?? "",
        StartedUtc = StartedUtc ?? "",
        EndedUtc = EndedUtc ?? "",
        DurationSec = DurationSec,
        Outcome = Outcome ?? "",
        Insured = Insured ?? "",
        InsuranceExpiresUtc = InsuranceExpiresUtc ?? "",
        InsuranceClaimed = InsuranceClaimed,
        Note = Note ?? ""
    };
}

public sealed class ModeProgress
{
    public HashSet<string> ActiveTasks { get; set; } = new();
    public HashSet<string> CompletedTasks { get; set; } = new();
    public HashSet<string> FailedTasks { get; set; } = new();
    public HashSet<string> DeferredTasks { get; set; } = new();
    public Dictionary<string, int> ObjectiveCounts { get; set; } = new();
    public Dictionary<string, bool> KappaFound { get; set; } = new();
    public Dictionary<string, int> HideoutLevels { get; set; } = new();
    public Dictionary<string, bool> KeysOwned { get; set; } = new();
    public Dictionary<string, bool> KeysPacked { get; set; } = new();
    public List<CustomMarker> CustomMarkers { get; set; } = new();
    public List<WeaponPreset> CustomPresets { get; set; } = new();
    public List<RaidLogEntry> RaidHistory { get; set; } = new();
    public HashSet<string> SeasonPerks { get; set; } = new();
    public string LastSyncLogInfo { get; set; } = "";

    public void EnsureNonNull()
    {
        ActiveTasks ??= new();
        CompletedTasks ??= new();
        FailedTasks ??= new();
        DeferredTasks ??= new();
        ObjectiveCounts ??= new();
        KappaFound ??= new();
        HideoutLevels ??= new();
        KeysOwned ??= new();
        KeysPacked ??= new();
        CustomMarkers ??= new();
        CustomPresets ??= new();
        RaidHistory ??= new();
        if (RaidHistory.Count > 100)
            RaidHistory = RaidHistory.Where(r => r != null).Take(100).ToList();
        SeasonPerks ??= new();
        LastSyncLogInfo ??= "";
    }

    public ModeProgress Clone()
    {
        EnsureNonNull();
        return new ModeProgress
        {
            ActiveTasks = new HashSet<string>(ActiveTasks),
            CompletedTasks = new HashSet<string>(CompletedTasks),
            FailedTasks = new HashSet<string>(FailedTasks),
            DeferredTasks = new HashSet<string>(DeferredTasks),
            ObjectiveCounts = new Dictionary<string, int>(ObjectiveCounts),
            KappaFound = new Dictionary<string, bool>(KappaFound),
            HideoutLevels = new Dictionary<string, int>(HideoutLevels),
            KeysOwned = new Dictionary<string, bool>(KeysOwned),
            KeysPacked = new Dictionary<string, bool>(KeysPacked),
            CustomMarkers = CustomMarkers.Where(m => m != null).Select(m => m.Clone()).ToList(),
            CustomPresets = CustomPresets.Where(p => p != null).Select(p => p.Clone()).ToList(),
            RaidHistory = RaidHistory.Where(r => r != null).Take(100).Select(r => r.Clone()).ToList(),
            SeasonPerks = new HashSet<string>(SeasonPerks),
            LastSyncLogInfo = LastSyncLogInfo
        };
    }
}

public sealed class CustomMarker
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Map { get; set; } = "";
    public double X { get; set; }
    public double Z { get; set; }
    public string Label { get; set; } = "";
    public string Color { get; set; } = "#c4a665";

    public CustomMarker Clone() => new()
    {
        Id = Id ?? "",
        Map = Map ?? "",
        X = X,
        Z = Z,
        Label = Label ?? "",
        Color = Color ?? "#c4a665"
    };
}

public sealed class ProgressRoot
{
    public Dictionary<string, ModeProgress> Modes { get; set; } = new()
    {
        ["regular"] = new ModeProgress(),
        ["pve"] = new ModeProgress(),
        ["pvp-season"] = new ModeProgress()
    };
}

public sealed record TaskStatusDelta(string TaskId, string PrevStatus, string NewStatus);

public sealed class ProgressStore
{
    private static readonly HashSet<string> ValidModes = new(StringComparer.Ordinal)
    {
        "regular", "pve", "pvp-season"
    };

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    private readonly string _filePath;
    private readonly object _lock = new();
    public ProgressRoot Data { get; private set; }

    public ProgressStore(string appDataDir)
    {
        _filePath = Path.Combine(appDataDir, "progress.json");
        Data = Load();
    }

    private ProgressRoot Load()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                var raw = File.ReadAllText(_filePath);
                var loaded = JsonSerializer.Deserialize<ProgressRoot>(raw, JsonOpts);
                if (loaded != null)
                {
                    loaded.Modes ??= new();
                    foreach (var m in ValidModes)
                    {
                        if (!loaded.Modes.TryGetValue(m, out var mp) || mp == null)
                            loaded.Modes[m] = new ModeProgress();
                        else
                            mp.EnsureNonNull();
                    }
                    return loaded;
                }
                BackupCorruptFile();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ProgressStore.Load failed: {ex.Message}");
            BackupCorruptFile();
        }
        return new ProgressRoot();
    }

    private void BackupCorruptFile()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                var bak = $"{_filePath}.corrupt.{DateTime.Now:yyyyMMddHHmmss}.bak";
                File.Copy(_filePath, bak, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ProgressStore backup failed: {ex.Message}");
        }
    }

    private ModeProgress GetModeUnsafe(string mode)
    {
        var safeMode = ValidModes.Contains(mode) ? mode : "regular";
        if (!Data.Modes.TryGetValue(safeMode, out var mp) || mp == null)
        {
            mp = new ModeProgress();
            Data.Modes[safeMode] = mp;
        }
        mp.EnsureNonNull();
        return mp;
    }

    /// <summary>
    /// Возвращает потокобезопасный снимок прогресса указанного режима.
    /// </summary>
    public ModeProgress GetMode(string mode)
    {
        lock (_lock)
        {
            return GetModeUnsafe(mode).Clone();
        }
    }

    public void ReplaceMode(string mode, ModeProgress updated)
    {
        if (!ValidModes.Contains(mode)) return;
        var clean = (updated ?? new ModeProgress()).Clone();
        lock (_lock)
        {
            Data.Modes[mode] = clean;
            SaveLocked();
        }
    }

    public bool ApplyQuestEvents(string mode, IEnumerable<(string taskId, string status)> events, string info)
    {
        if (!ValidModes.Contains(mode)) mode = "regular";
        var changed = false;
        lock (_lock)
        {
            var mp = GetModeUnsafe(mode);
            foreach (var (taskId, status) in events)
            {
                if (string.IsNullOrWhiteSpace(taskId)) continue;
                switch (status)
                {
                    case "started":
                        if (!mp.CompletedTasks.Contains(taskId))
                        {
                            changed |= mp.ActiveTasks.Add(taskId);
                            changed |= mp.FailedTasks.Remove(taskId);
                        }
                        break;
                    case "complete":
                        changed |= mp.CompletedTasks.Add(taskId);
                        changed |= mp.ActiveTasks.Remove(taskId);
                        changed |= mp.FailedTasks.Remove(taskId);
                        break;
                    case "failed":
                        if (!mp.CompletedTasks.Contains(taskId))
                        {
                            changed |= mp.FailedTasks.Add(taskId);
                            changed |= mp.ActiveTasks.Remove(taskId);
                        }
                        break;
                }
            }
            if (!string.IsNullOrEmpty(info))
                mp.LastSyncLogInfo = info;
            if (changed || !string.IsNullOrEmpty(info))
                SaveLocked();
        }
        return changed;
    }

    private static string GetTaskStatusUnsafe(ModeProgress mp, string taskId)
    {
        if (mp.CompletedTasks.Contains(taskId)) return "complete";
        if (mp.ActiveTasks.Contains(taskId)) return "active";
        if (mp.FailedTasks.Contains(taskId)) return "failed";
        return "none";
    }

    private static void SetTaskStatusUnsafe(ModeProgress mp, string taskId, string status)
    {
        mp.ActiveTasks.Remove(taskId);
        mp.CompletedTasks.Remove(taskId);
        mp.FailedTasks.Remove(taskId);
        switch (status)
        {
            case "active": mp.ActiveTasks.Add(taskId); break;
            case "complete": mp.CompletedTasks.Add(taskId); break;
            case "failed": mp.FailedTasks.Add(taskId); break;
        }
    }

    public List<TaskStatusDelta> ApplyScreenSyncTasks(string mode, IEnumerable<(string taskId, string status)> updates, string info)
    {
        if (!ValidModes.Contains(mode)) mode = "regular";
        var deltas = new List<TaskStatusDelta>();
        lock (_lock)
        {
            var mp = GetModeUnsafe(mode);
            var batchInitial = new Dictionary<string, string>(StringComparer.Ordinal);
            var batchCurrent = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var (taskId, rawStatus) in updates)
            {
                if (string.IsNullOrWhiteSpace(taskId)) continue;
                var next = rawStatus switch
                {
                    "active" or "started" => "active",
                    "complete" => "complete",
                    "failed" => "failed",
                    _ => ""
                };
                if (string.IsNullOrEmpty(next)) continue;

                var cur = GetTaskStatusUnsafe(mp, taskId);
                if (cur == next) continue;

                // Strictly no downgrade from complete; allowed:
                // none -> active|complete|failed, active -> complete|failed, failed -> active|complete
                bool allowed = cur switch
                {
                    "none" => next is "active" or "complete" or "failed",
                    "active" => next is "complete" or "failed",
                    "failed" => next is "active" or "complete",
                    "complete" => false,
                    _ => false
                };
                if (!allowed) continue;

                if (!batchInitial.ContainsKey(taskId))
                    batchInitial[taskId] = cur;
                SetTaskStatusUnsafe(mp, taskId, next);
                batchCurrent[taskId] = next;
            }

            foreach (var (taskId, prev) in batchInitial)
            {
                var finalStatus = batchCurrent[taskId];
                if (!string.Equals(prev, finalStatus, StringComparison.Ordinal))
                    deltas.Add(new TaskStatusDelta(taskId, prev, finalStatus));
            }

            if (deltas.Count > 0)
            {
                if (!string.IsNullOrEmpty(info))
                    mp.LastSyncLogInfo = info;
                SaveLocked();
            }
        }
        return deltas;
    }

    public List<TaskStatusDelta> RevertTaskDeltas(string mode, IEnumerable<TaskStatusDelta> deltas, string info)
    {
        if (!ValidModes.Contains(mode)) mode = "regular";
        var reverted = new List<TaskStatusDelta>();
        lock (_lock)
        {
            var mp = GetModeUnsafe(mode);
            foreach (var d in deltas)
            {
                if (d == null || string.IsNullOrWhiteSpace(d.TaskId)) continue;
                var cur = GetTaskStatusUnsafe(mp, d.TaskId);
                if (!string.Equals(cur, d.NewStatus, StringComparison.Ordinal))
                    continue;
                if (d.PrevStatus is not ("none" or "active" or "complete" or "failed"))
                    continue;

                SetTaskStatusUnsafe(mp, d.TaskId, d.PrevStatus);
                reverted.Add(d);
            }

            if (reverted.Count > 0)
            {
                if (!string.IsNullOrEmpty(info))
                    mp.LastSyncLogInfo = info;
                SaveLocked();
            }
        }
        return reverted;
    }

    public void Save()
    {
        lock (_lock)
        {
            SaveLocked();
        }
    }

    private void SaveLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(_filePath)!;
            Directory.CreateDirectory(dir);
            var tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Data, JsonOpts));
            File.Move(tmp, _filePath, overwrite: true);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ProgressStore.Save failed: {ex.Message}");
        }
    }
}
