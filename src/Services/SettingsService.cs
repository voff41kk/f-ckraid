using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace RaidCommand.Services;

public sealed class HideoutTimer
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Label { get; set; } = "";
    public string EndUtc { get; set; } = "";
}

public sealed class HotkeyConfig
{
    public string Ocr { get; set; } = "F7";
    public string Overlay { get; set; } = "F8";
    public string ClickThrough { get; set; } = "F9";
    public string Center { get; set; } = "F10";

    public bool SameAs(HotkeyConfig? other) =>
        other != null
        && string.Equals(Ocr, other.Ocr, StringComparison.OrdinalIgnoreCase)
        && string.Equals(Overlay, other.Overlay, StringComparison.OrdinalIgnoreCase)
        && string.Equals(ClickThrough, other.ClickThrough, StringComparison.OrdinalIgnoreCase)
        && string.Equals(Center, other.Center, StringComparison.OrdinalIgnoreCase);

    public HotkeyConfig Normalized() => new()
    {
        Ocr = string.IsNullOrWhiteSpace(Ocr) ? "F7" : Ocr.Trim(),
        Overlay = string.IsNullOrWhiteSpace(Overlay) ? "F8" : Overlay.Trim(),
        ClickThrough = string.IsNullOrWhiteSpace(ClickThrough) ? "F9" : ClickThrough.Trim(),
        Center = string.IsNullOrWhiteSpace(Center) ? "F10" : Center.Trim()
    };
}

public sealed class AppSettings
{
    public string GameMode { get; set; } = "regular"; // regular | pve | pvp-season
    public string Theme { get; set; } = "olive"; // olive | multicam | metal | telnyashka
    public string CustomBgColor { get; set; } = ""; // optional hex override like #101214
    public string Nickname { get; set; } = Environment.UserName;
    public string ScreenshotsPath { get; set; } = "";
    public string LogsPath { get; set; } = "";
    public bool AutoDeleteScreenshots { get; set; } = false;
    public bool AutoSwitchMap { get; set; } = true;
    public bool AutoSwitchFloor { get; set; } = true;
    public bool AutoSwitchMode { get; set; } = true;
    public bool AutoSyncQuestsFromLogs { get; set; } = true;
    public bool EnableOcrHotkey { get; set; } = true;
    public bool ShowBossMascot { get; set; } = true;
    public string BossMascotId { get; set; } = "tagilla"; // tagilla | killa | shturman | reshala | anime | off
    public bool ShowDancingMascot { get; set; } = true;
    public string CustomMascotPath { get; set; } = "";
    public string SquadRelayUrl { get; set; } = "";
    public int SquadPort { get; set; } = 47651;
    public bool OverlayEnabled { get; set; } = false;
    public double OverlayOpacity { get; set; } = 0.88;
    public double OverlayLeft { get; set; } = 24;
    public double OverlayTop { get; set; } = 24;
    public double OverlayWidth { get; set; } = 360;
    public double OverlayHeight { get; set; } = 360;
    public bool OverlayClickThrough { get; set; } = false;
    public string LastMap { get; set; } = "customs";
    public int PlayerLevel { get; set; } = 1;

    // v0.3.0 additions (100% backward compatible with old settings.json)
    public bool SoundPingsEnabled { get; set; } = true;
    public string CultistEndUtc { get; set; } = "";
    public string CultistMode { get; set; } = "";
    public List<string> MapLayers { get; set; } = new();
    public List<string> LootCategoryFilter { get; set; } = new();
    public string UpdateRepo { get; set; } = "";
    public bool AutoCheckUpdates { get; set; } = true;
    public bool AutoSyncDataOnStart { get; set; } = true;
    public List<HideoutTimer> HideoutTimers { get; set; } = new();
    public HotkeyConfig Hotkeys { get; set; } = new();
}

public sealed class SettingsService
{
    public const string AppVersion = "0.3.2";
    // Default GitHub repository so friends get auto-updates out of the box
    public const string DefaultUpdateRepo = "voff41kk/f-ckraid";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    private readonly object _lock = new();

    public string AppDataDir { get; }
    public string SettingsFile { get; }
    public string CacheDir { get; }
    public AppSettings Current { get; private set; }

    public SettingsService()
    {
        AppDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "RaidCommand");
        CacheDir = Path.Combine(AppDataDir, "cache");
        SettingsFile = Path.Combine(AppDataDir, "settings.json");
        Directory.CreateDirectory(AppDataDir);
        Directory.CreateDirectory(CacheDir);
        Current = Load();
        EnsureDefaults(Current);
        AutoDetectPathsIfMissing();
        Save();
    }

    private static void EnsureDefaults(AppSettings s)
    {
        s.MapLayers ??= new();
        s.LootCategoryFilter ??= new();
        s.HideoutTimers ??= new();
        s.Hotkeys = (s.Hotkeys ?? new HotkeyConfig()).Normalized();
        s.CustomBgColor ??= "";
        s.CultistEndUtc ??= "";
        s.CultistMode ??= "";
        s.UpdateRepo ??= "";
        if (string.IsNullOrWhiteSpace(s.UpdateRepo) && !string.IsNullOrWhiteSpace(DefaultUpdateRepo))
            s.UpdateRepo = DefaultUpdateRepo;
    }

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFile))
            {
                var json = File.ReadAllText(SettingsFile);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOpts);
                if (loaded != null) return loaded;
                BackupCorruptFile();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"SettingsService.Load failed: {ex.Message}");
            BackupCorruptFile();
        }
        return new AppSettings();
    }

    private void BackupCorruptFile()
    {
        try
        {
            if (File.Exists(SettingsFile))
            {
                var bak = $"{SettingsFile}.corrupt.{DateTime.Now:yyyyMMddHHmmss}.bak";
                File.Copy(SettingsFile, bak, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"SettingsService backup failed: {ex.Message}");
        }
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
            Directory.CreateDirectory(AppDataDir);
            EnsureDefaults(Current);
            var tmp = SettingsFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, JsonOpts));
            File.Move(tmp, SettingsFile, overwrite: true);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"SettingsService.Save failed: {ex.Message}");
        }
    }

    public void Update(Action<AppSettings> mutate)
    {
        lock (_lock)
        {
            mutate(Current);
            SaveLocked();
        }
    }

    public void AutoDetectPathsIfMissing(bool force = false)
    {
        if (force || string.IsNullOrWhiteSpace(Current.ScreenshotsPath) || !Directory.Exists(Current.ScreenshotsPath))
        {
            var foundShot = DetectScreenshotsPath();
            if (!string.IsNullOrEmpty(foundShot))
                Current.ScreenshotsPath = foundShot;
        }

        if (force || string.IsNullOrWhiteSpace(Current.LogsPath) || !Directory.Exists(Current.LogsPath))
        {
            var foundLogs = DetectLogsPath();
            if (!string.IsNullOrEmpty(foundLogs))
                Current.LogsPath = foundLogs;
        }
    }

    public static string DetectScreenshotsPath()
    {
        var candidates = new List<string>();
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (!string.IsNullOrEmpty(docs))
            candidates.Add(Path.Combine(docs, "Escape from Tarkov", "Screenshots"));

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(userProfile))
        {
            candidates.Add(Path.Combine(userProfile, "Documents", "Escape from Tarkov", "Screenshots"));
            candidates.Add(Path.Combine(userProfile, "OneDrive", "Documents", "Escape from Tarkov", "Screenshots"));
            candidates.Add(Path.Combine(userProfile, "OneDrive", "Документы", "Escape from Tarkov", "Screenshots"));
        }

        var oneDrive = Environment.GetEnvironmentVariable("OneDrive");
        if (!string.IsNullOrEmpty(oneDrive))
        {
            candidates.Add(Path.Combine(oneDrive, "Documents", "Escape from Tarkov", "Screenshots"));
            candidates.Add(Path.Combine(oneDrive, "Документы", "Escape from Tarkov", "Screenshots"));
        }

        foreach (var path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Directory.Exists(path)) return path;
        }

        // Default fallback (created later or shown to user)
        return candidates.FirstOrDefault() ?? "";
    }

    public static string DetectLogsPath()
    {
        var candidates = new List<string>
        {
            @"C:\Battlestate Games\Escape from Tarkov\Logs",
            @"D:\Battlestate Games\Escape from Tarkov\Logs",
            @"E:\Battlestate Games\Escape from Tarkov\Logs",
            @"C:\Program Files (x86)\Steam\steamapps\common\Escape from Tarkov\Logs",
            @"D:\SteamLibrary\steamapps\common\Escape from Tarkov\Logs",
            @"E:\SteamLibrary\steamapps\common\Escape from Tarkov\Logs",
            @"C:\Program Files (x86)\Steam\steamapps\common\Escape from Tarkov\build\Logs",
            @"D:\SteamLibrary\steamapps\common\Escape from Tarkov\build\Logs",
            @"E:\SteamLibrary\steamapps\common\Escape from Tarkov\build\Logs"
        };

        // Check all fixed drives for standard EFT paths
        try
        {
            foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
            {
                candidates.Add(Path.Combine(d.RootDirectory.FullName, "Battlestate Games", "Escape from Tarkov", "Logs"));
                candidates.Add(Path.Combine(d.RootDirectory.FullName, "Games", "Escape from Tarkov", "Logs"));
                candidates.Add(Path.Combine(d.RootDirectory.FullName, "SteamLibrary", "steamapps", "common", "Escape from Tarkov", "Logs"));
                candidates.Add(Path.Combine(d.RootDirectory.FullName, "SteamLibrary", "steamapps", "common", "Escape from Tarkov", "build", "Logs"));
            }
        }
        catch { }

        // Prefer a folder that actually contains log_* subdirectories
        string? firstExisting = null;
        foreach (var path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(path)) continue;
            firstExisting ??= path;
            try
            {
                if (Directory.EnumerateDirectories(path, "log_*").Any())
                    return path;
            }
            catch { }
        }

        return firstExisting ?? "";
    }
}
