using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace RaidCommand.Services;

public sealed record PlayerPosition(
    double X,
    double Y,
    double Z,
    double Qx,
    double Qy,
    double Qz,
    double Qw,
    double ForwardX,
    double ForwardZ,
    double HeadingDeg,
    string SourceFile,
    DateTime Timestamp);

public sealed class ScreenshotWatcher : IDisposable
{
    // Format examples:
    // 2026-12-22[13-00]_-49.9, 12.1, -51.8_0.0, -0.8, 0.1, -0.5_14.08 (0).png
    // 2026-12-22[13-00]_-49.91, 12.15, -51.82_-0.01234, -0.70710, 0.01234, 0.70710_1.0.0.12345 (0).png
    private static readonly Regex PosQuatRegex = new(
        @"_(-?\d+(?:\.\d+)?),\s*(-?\d+(?:\.\d+)?),\s*(-?\d+(?:\.\d+)?)_(-?\d+(?:\.\d+)?),\s*(-?\d+(?:\.\d+)?),\s*(-?\d+(?:\.\d+)?),\s*(-?\d+(?:\.\d+)?)_",
        RegexOptions.Compiled);

    private static readonly Regex PosOnlyRegex = new(
        @"_(-?\d+(?:\.\d+)?),\s*(-?\d+(?:\.\d+)?),\s*(-?\d+(?:\.\d+)?)_",
        RegexOptions.Compiled);

    private FileSystemWatcher? _watcher;
    private readonly object _dedupLock = new();
    private string _currentPath = "";
    private string _lastHandledFile = "";
    private DateTime _lastHandledTime = DateTime.MinValue;
    public bool AutoDelete { get; set; }
    public PlayerPosition? LastPosition { get; private set; }
    public bool IsWatching => _watcher is { EnableRaisingEvents: true };
    public string WatchingPath => _currentPath;

    public event Action<PlayerPosition>? PositionDetected;
    public event Action<string>? StatusChanged;

    public void Start(string folderPath)
    {
        Stop();
        _currentPath = folderPath ?? "";
        if (string.IsNullOrWhiteSpace(_currentPath) || !Directory.Exists(_currentPath))
        {
            StatusChanged?.Invoke("Папка скриншотов не найдена");
            return;
        }

        try
        {
            _watcher = new FileSystemWatcher(_currentPath)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.LastWrite,
                Filter = "*.png",
                IncludeSubdirectories = false,
                EnableRaisingEvents = true
            };
            _watcher.Created += OnFileEvent;
            _watcher.Renamed += (_, e) => OnFileEvent(this, new FileSystemEventArgs(WatcherChangeTypes.Created, _currentPath, e.Name));
            StatusChanged?.Invoke($"Слежение за скриншотами: {_currentPath}");
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke($"Ошибка слежения за скриншотами: {ex.Message}");
        }
    }

    public void Stop()
    {
        if (_watcher != null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }
    }

    public PlayerPosition? ReadLatestExisting()
    {
        if (string.IsNullOrWhiteSpace(_currentPath) || !Directory.Exists(_currentPath))
            return null;

        try
        {
            var latest = new DirectoryInfo(_currentPath)
                .GetFiles("*.png")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault(f => TryParseFilename(f.Name, out _));

            if (latest != null && TryParseFilename(latest.Name, out var pos))
            {
                LastPosition = pos;
                return pos;
            }
        }
        catch { }
        return null;
    }

    private void OnFileEvent(object? sender, FileSystemEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Name)) return;
        if (!TryParseFilename(e.Name, out var pos)) return;

        // Deduplicate rapid Created+Renamed events for the same file
        var now = DateTime.UtcNow;
        lock (_dedupLock)
        {
            if (string.Equals(_lastHandledFile, e.FullPath, StringComparison.OrdinalIgnoreCase) &&
                (now - _lastHandledTime).TotalSeconds < 2)
                return;

            _lastHandledFile = e.FullPath;
            _lastHandledTime = now;
        }
        LastPosition = pos;

        PositionDetected?.Invoke(pos);

        if (AutoDelete)
        {
            _ = Task.Run(async () =>
            {
                for (int i = 0; i < 6; i++)
                {
                    await Task.Delay(500);
                    try
                    {
                        if (File.Exists(e.FullPath))
                            File.Delete(e.FullPath);
                        return;
                    }
                    catch { }
                }
            });
        }
    }

    public static bool TryParseFilename(string filename, out PlayerPosition position)
    {
        position = default!;
        var name = Path.GetFileName(filename);
        var inv = CultureInfo.InvariantCulture;

        var m = PosQuatRegex.Match(name);
        if (m.Success)
        {
            var x = double.Parse(m.Groups[1].Value, inv);
            var y = double.Parse(m.Groups[2].Value, inv);
            var z = double.Parse(m.Groups[3].Value, inv);
            var qx = double.Parse(m.Groups[4].Value, inv);
            var qy = double.Parse(m.Groups[5].Value, inv);
            var qz = double.Parse(m.Groups[6].Value, inv);
            var qw = double.Parse(m.Groups[7].Value, inv);

            // Unity left-handed Y-up: rotate forward vector (0, 0, 1) by quaternion q
            var fx = 2.0 * (qx * qz + qw * qy);
            var fz = 1.0 - 2.0 * (qx * qx + qy * qy);
            var heading = Math.Atan2(fx, fz) * (180.0 / Math.PI);
            if (heading < 0) heading += 360.0;

            position = new PlayerPosition(x, y, z, qx, qy, qz, qw, fx, fz, heading, name, DateTime.Now);
            return true;
        }

        var m2 = PosOnlyRegex.Match(name);
        if (m2.Success)
        {
            var x = double.Parse(m2.Groups[1].Value, inv);
            var y = double.Parse(m2.Groups[2].Value, inv);
            var z = double.Parse(m2.Groups[3].Value, inv);
            position = new PlayerPosition(x, y, z, 0, 0, 0, 1, 0, 1, 0, name, DateTime.Now);
            return true;
        }

        return false;
    }

    public void Dispose() => Stop();
}
