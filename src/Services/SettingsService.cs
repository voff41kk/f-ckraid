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
    public string ScreenSync { get; set; } = "F6";

    public bool SameAs(HotkeyConfig? other) =>
        other != null
        && string.Equals(Ocr, other.Ocr, StringComparison.OrdinalIgnoreCase)
        && string.Equals(Overlay, other.Overlay, StringComparison.OrdinalIgnoreCase)
        && string.Equals(ClickThrough, other.ClickThrough, StringComparison.OrdinalIgnoreCase)
        && string.Equals(Center, other.Center, StringComparison.OrdinalIgnoreCase)
        && string.Equals(ScreenSync, other.ScreenSync, StringComparison.OrdinalIgnoreCase);

    public HotkeyConfig Normalized() => new()
    {
        Ocr = string.IsNullOrWhiteSpace(Ocr) ? "F7" : Ocr.Trim(),
        Overlay = string.IsNullOrWhiteSpace(Overlay) ? "F8" : Overlay.Trim(),
        ClickThrough = string.IsNullOrWhiteSpace(ClickThrough) ? "F9" : ClickThrough.Trim(),
        Center = string.IsNullOrWhiteSpace(Center) ? "F10" : Center.Trim(),
        ScreenSync = string.IsNullOrWhiteSpace(ScreenSync) ? "F6" : ScreenSync.Trim()
    };
}

public sealed class AppSettings
{
    public string GameMode { get; set; } = "regular"; // regular | pve | pvp-season
    public string Theme { get; set; } = "ios-dark"; // ios-dark | midnight | slate | warm | sage (legacy: olive | multicam | metal | telnyashka)
    public string CustomBgColor { get; set; } = ""; // optional hex override like #101214
    public string Nickname { get; set; } = "Оператор";
    public string ScreenshotsPath { get; set; } = "";
    public string LogsPath { get; set; } = "";
    public bool AutoDeleteScreenshots { get; set; } = false;
    public bool AutoSwitchMap { get; set; } = true;
    public bool AutoSwitchFloor { get; set; } = true;
    public bool AutoSwitchMode { get; set; } = true;
    public bool AutoSyncQuestsFromLogs { get; set; } = true;
    public bool EnableOcrHotkey { get; set; } = true;
    public bool ShowBossMascot { get; set; } = false;
    public string BossMascotId { get; set; } = "tagilla"; // tagilla | killa | shturman | reshala | anime | off
    public bool ShowDancingMascot { get; set; } = false;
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

    // v0.4.0 additions (opt-in EFT menu screen OCR auto-sync)
    public bool AutoScreenSyncEnabled { get; set; } = true;
    public bool ScreenSyncLevel { get; set; } = true;
    public bool ScreenSyncQuests { get; set; } = true;
    public bool ScreenSyncShowToasts { get; set; } = true;

    // v0.5.0 additions
    public bool OnboardingDismissed { get; set; } = false;
    public string PmcFaction { get; set; } = ""; // "" | "USEC" | "BEAR"

    // v0.6.0 additions
    public int UiSchemaVersion { get; set; } = 0;

    // v0.7.0 additions
    public string UiLayout { get; set; } = "ios"; // ios | classic
    public bool AutoShowOverlayInRaid { get; set; } = false;

    // v0.11.0 additions (RaidHub New Year · UNTAR Control)
    public bool WinterEffectsEnabled { get; set; } = true;
}

public sealed record EftLogsInstall(string Path, string Version, DateTime LastWriteUtc, string SessionName);

public sealed class SettingsService
{
    public const string AppVersion = "0.11.2";
    public const int CurrentUiSchemaVersion = 4;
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
    public string? PendingLogsSwitchNotice { get; set; }
    public bool LogsPathSwitchedOnStart { get; private set; }
    public string? LogsSwitchedFrom { get; private set; }
    public string? LogsSwitchedTo { get; private set; }
    public string? LogsSwitchedVersion { get; private set; }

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
        ApplyMigrations(Current);
        EnsureDefaults(Current);
        AutoDetectPathsIfMissing();
        Save();
    }

    private static void ApplyMigrations(AppSettings s)
    {
        if (s.UiSchemaVersion < 2)
        {
            // One-time migration from legacy default theme ("olive" with no custom bg) to iOS Graphite Dark
            if (string.Equals(s.Theme, "olive", StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrWhiteSpace(s.CustomBgColor))
            {
                s.Theme = "ios-dark";
            }
        }
        if (s.UiSchemaVersion < 3)
        {
            s.AutoScreenSyncEnabled = true;
        }
        if (s.UiSchemaVersion < 4)
        {
            s.WinterEffectsEnabled = true;
            if (string.Equals(s.Theme, "ios-dark", StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrWhiteSpace(s.CustomBgColor))
            {
                s.Theme = "untar-winter";
            }
        }
        if (s.UiSchemaVersion < CurrentUiSchemaVersion)
        {
            s.UiSchemaVersion = CurrentUiSchemaVersion;
        }
    }

    private static void EnsureDefaults(AppSettings s)
    {
        if (string.IsNullOrWhiteSpace(s.Theme))
            s.Theme = "untar-winter";
        var ul = (s.UiLayout ?? "").Trim().ToLowerInvariant();
        s.UiLayout = ul is "ios" or "classic" ? ul : "ios";
        s.MapLayers ??= new();
        s.LootCategoryFilter ??= new();
        s.HideoutTimers ??= new();
        s.Hotkeys = (s.Hotkeys ?? new HotkeyConfig()).Normalized();
        s.CustomBgColor ??= "";
        s.CultistEndUtc ??= "";
        s.CultistMode ??= "";
        var pf = (s.PmcFaction ?? "").Trim().ToUpperInvariant();
        s.PmcFaction = pf is "USEC" or "BEAR" ? pf : "";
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

    private static readonly System.Text.RegularExpressions.Regex LogFolderMetaRegex = new(
        @"^log_(\d{4})\.(\d{2})\.(\d{2})_(\d{2})-(\d{2})-(\d{2})(?:_([0-9][0-9A-Za-z.\-]+))?$",
        System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase,
        TimeSpan.FromMilliseconds(150));

    public void AutoDetectPathsIfMissing(bool force = false)
    {
        if (force || string.IsNullOrWhiteSpace(Current.ScreenshotsPath) || !Directory.Exists(Current.ScreenshotsPath))
        {
            var foundShot = DetectScreenshotsPath();
            if (!string.IsNullOrEmpty(foundShot))
                Current.ScreenshotsPath = foundShot;
        }

        if (TryAutoSelectNewerLogsPath(out var switchedFrom, out var switchedTo, out var newVer))
        {
            if (!string.IsNullOrWhiteSpace(switchedTo))
            {
                LogsPathSwitchedOnStart = true;
                LogsSwitchedFrom = switchedFrom;
                LogsSwitchedTo = switchedTo;
                LogsSwitchedVersion = newVer;
                if (!string.IsNullOrWhiteSpace(switchedFrom))
                {
                    var verLabel = string.IsNullOrWhiteSpace(newVer) ? "" : $" ({newVer})";
                    PendingLogsSwitchNotice = $"Логи EFT переключены на свежую установку{verLabel}: {switchedTo}";
                }
            }
        }
        else if (force)
        {
            var foundLogs = DetectLogsPath();
            if (!string.IsNullOrEmpty(foundLogs))
                Current.LogsPath = foundLogs;
        }
    }

    public bool TryAutoSelectNewerLogsPath(out string? switchedFrom, out string? switchedTo, out string? newVersion)
    {
        switchedFrom = null;
        switchedTo = null;
        newVersion = null;

        var installs = DetectLogsInstallations();
        if (installs.Count == 0)
            return false;

        var newest = installs[0];
        var currentPath = Current.LogsPath ?? "";

        if (string.IsNullOrWhiteSpace(currentPath) || !Directory.Exists(currentPath))
        {
            if (PathsEqual(currentPath, newest.Path))
                return false;
            switchedFrom = string.IsNullOrWhiteSpace(currentPath) ? null : currentPath;
            switchedTo = newest.Path;
            newVersion = newest.Version;
            Current.LogsPath = newest.Path;
            Save();
            return true;
        }

        // Only auto-switch when the configured folder is a known standard EFT install
        var isStandardInstall = GetLogsPathCandidates().Any(c => PathsEqual(c, currentPath));
        if (!isStandardInstall)
            return false;

        if (PathsEqual(currentPath, newest.Path))
            return false;

        var currentInstall = installs.FirstOrDefault(i => PathsEqual(i.Path, currentPath));
        if (currentInstall == null || (newest.LastWriteUtc - currentInstall.LastWriteUtc) >= TimeSpan.FromMinutes(10))
        {
            switchedFrom = currentPath;
            switchedTo = newest.Path;
            newVersion = newest.Version;
            Current.LogsPath = newest.Path;
            Save();
            return true;
        }

        return false;
    }

    public static bool PathsEqual(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            return false;
        try
        {
            var na = Path.TrimEndingDirectorySeparator(Path.GetFullPath(a.Trim()));
            var nb = Path.TrimEndingDirectorySeparator(Path.GetFullPath(b.Trim()));
            return string.Equals(na, nb, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(a.Trim().TrimEnd('\\', '/'), b.Trim().TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
        }
    }

    public static bool TryParseLogFolderMeta(string dirPath, out DateTime timestampUtc, out string version, out string sessionName)
    {
        sessionName = Path.GetFileName(dirPath.TrimEnd('\\', '/'));
        version = "";
        timestampUtc = DateTime.MinValue;

        if (!string.IsNullOrEmpty(sessionName))
        {
            try
            {
                var m = LogFolderMetaRegex.Match(sessionName);
                if (m.Success)
                {
                    int year = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                    int month = int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                    int day = int.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
                    int hour = int.Parse(m.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture);
                    int min = int.Parse(m.Groups[5].Value, System.Globalization.CultureInfo.InvariantCulture);
                    int sec = int.Parse(m.Groups[6].Value, System.Globalization.CultureInfo.InvariantCulture);
                    version = m.Groups[7].Success ? m.Groups[7].Value : "";
                    var localDt = new DateTime(year, month, day, hour, min, sec, DateTimeKind.Local);
                    timestampUtc = localDt.ToUniversalTime();
                    return true;
                }
            }
            catch { }
        }

        // Fallback: newest *.log file inside directory, then directory LastWriteTimeUtc
        try
        {
            DateTime newestLog = DateTime.MinValue;
            foreach (var f in Directory.EnumerateFiles(dirPath, "*.log"))
            {
                try
                {
                    var wt = File.GetLastWriteTimeUtc(f);
                    if (wt > newestLog) newestLog = wt;
                }
                catch { }
            }
            if (newestLog > DateTime.MinValue)
            {
                timestampUtc = newestLog;
                return false;
            }
        }
        catch { }

        try
        {
            timestampUtc = Directory.GetLastWriteTimeUtc(dirPath);
        }
        catch { }
        return false;
    }

    public static EftLogsInstall? InspectLogsDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return null;

        try
        {
            var logDirs = Directory.GetDirectories(path, "log_*");
            if (logDirs.Length > 0)
            {
                DateTime bestTs = DateTime.MinValue;
                DateTime bestFileTs = DateTime.MinValue;
                string bestVer = "";
                string bestSession = "";
                foreach (var d in logDirs)
                {
                    TryParseLogFolderMeta(d, out var tsUtc, out var ver, out var sess);
                    DateTime fileTs = DateTime.MinValue;
                    try
                    {
                        foreach (var f in Directory.EnumerateFiles(d, "*.log"))
                        {
                            try
                            {
                                var wt = File.GetLastWriteTimeUtc(f);
                                if (wt > fileTs) fileTs = wt;
                            }
                            catch { }
                        }
                    }
                    catch { }

                    if (tsUtc > bestTs || (tsUtc == bestTs && fileTs > bestFileTs))
                    {
                        bestTs = tsUtc;
                        bestFileTs = fileTs;
                        bestVer = ver;
                        bestSession = sess;
                    }
                }
                return new EftLogsInstall(path, bestVer, bestTs, bestSession);
            }

            // Fallback: user selected a single log_* directory containing *.log files directly
            DateTime newestDirect = DateTime.MinValue;
            foreach (var f in Directory.EnumerateFiles(path, "*.log"))
            {
                try
                {
                    var wt = File.GetLastWriteTimeUtc(f);
                    if (wt > newestDirect) newestDirect = wt;
                }
                catch { }
            }
            if (newestDirect > DateTime.MinValue)
            {
                TryParseLogFolderMeta(path, out var tsUtc, out var ver, out var sess);
                return new EftLogsInstall(path, ver, tsUtc > DateTime.MinValue ? tsUtc : newestDirect, sess);
            }
        }
        catch { }

        return null;
    }

    internal static bool IsStandardLogsPath(string path) =>
        !string.IsNullOrWhiteSpace(path) &&
        GetLogsPathCandidates().Any(c => PathsEqual(c, path));

    private static List<string> GetLogsPathCandidates()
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

        return candidates
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static List<EftLogsInstall> DetectLogsInstallations()
    {
        var installs = new List<EftLogsInstall>();
        foreach (var path in GetLogsPathCandidates())
        {
            var info = InspectLogsDirectory(path);
            if (info != null)
                installs.Add(info);
        }

        return installs
            .OrderByDescending(i => i.LastWriteUtc)
            .ToList();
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
        var newest = DetectLogsInstallations().FirstOrDefault();
        if (newest != null)
            return newest.Path;

        string? firstExisting = null;
        foreach (var path in GetLogsPathCandidates())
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
