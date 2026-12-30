using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using RaidCommand.Services;

namespace RaidCommand;

public partial class MainWindow : Window
{
    private static readonly JsonSerializerOptions CamelOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly JsonSerializerOptions CaseInsensitiveOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly SettingsService _settings;
    private readonly TarkovApiService _api;
    private readonly ProgressStore _progress;
    private readonly ScreenshotWatcher _shotWatcher;
    private readonly LogWatcher _logWatcher;
    private readonly HotkeyService _hotkeys;
    private readonly ItemOcrService _ocr;
    private readonly SquadRelayService _squad;
    private readonly WikiImageService _wiki;
    private readonly QuestGuideService _guides;
    private readonly NewsService _news;
    private readonly ScreenSyncService _screenSync;
    private readonly DispatcherTimer _lastMapSaveTimer;
    private readonly List<string> _pendingHotkeyWarnings = new();
    private string _pendingLastMap = "";
    private object? _lastSquadGear;
    private string _lastSquadStatus = "alive";
    private object? _lastSquadNeededItems;
    private OverlayWindow? _overlay;
    private ItemPopupWindow? _itemPopup;
    private bool _overlayAutoShown;
    private bool _overlayDismissedInRaid;
    private bool _webReady;
    private int _isSyncingFlag;
    private UpdateCheckResult? _lastUpdateInfo;

    public MainWindow()
    {
        InitializeComponent();

        _settings = new SettingsService();
        _api = new TarkovApiService(_settings.CacheDir);
        _progress = new ProgressStore(_settings.AppDataDir);
        _shotWatcher = new ScreenshotWatcher();
        _logWatcher = new LogWatcher();
        _hotkeys = new HotkeyService();
        _ocr = new ItemOcrService();
        _squad = new SquadRelayService();
        _wiki = new WikiImageService(_settings.AppDataDir, _settings.CacheDir);
        _guides = new QuestGuideService(_settings.CacheDir);
        _news = new NewsService(_settings.CacheDir);
        _screenSync = new ScreenSyncService(_settings, _progress, _logWatcher);

        _lastMapSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _lastMapSaveTimer.Tick += (_, _) =>
        {
            _lastMapSaveTimer.Stop();
            if (!string.IsNullOrWhiteSpace(_pendingLastMap) &&
                !string.Equals(_settings.Current.LastMap, _pendingLastMap, StringComparison.OrdinalIgnoreCase))
            {
                var map = _pendingLastMap;
                _settings.Update(s => s.LastMap = map);
            }
        };

        WireEvents();
        ApplyThemeChrome(_settings.Current.Theme, _settings.Current.CustomBgColor);

        Loaded += async (_, _) =>
        {
            var hkWarnings = _hotkeys.Attach(this, _settings.Current.Hotkeys);
            UpdateHotkeyChrome();
            if (hkWarnings.Count > 0)
            {
                lock (_pendingHotkeyWarnings)
                {
                    _pendingHotkeyWarnings.AddRange(hkWarnings);
                }
            }
            await InitWebViewAsync();
            StartWatchers();
            _screenSync.Start();
        };

        Closing += (_, _) =>
        {
            _lastMapSaveTimer.Stop();
            _hotkeys.Dispose();
            _shotWatcher.Dispose();
            _screenSync.Dispose();
            _logWatcher.Dispose();
            _squad.Dispose();
            _overlay?.Close();
            _itemPopup?.Close();
        };

        StateChanged += (_, _) =>
        {
            MaxBtn.Content = WindowState == WindowState.Maximized ? "❐" : "□";
        };
    }

    private void WireEvents()
    {
        _shotWatcher.AutoDelete = _settings.Current.AutoDeleteScreenshots;
        _shotWatcher.PositionDetected += pos =>
        {
            SendToAll(new { type = "position", data = pos });
            _ = _squad.BroadcastAsync(new
            {
                kind = "pos",
                peerId = _squad.PeerId,
                nickname = _settings.Current.Nickname,
                map = string.IsNullOrEmpty(_logWatcher.CurrentMap) ? _settings.Current.LastMap : _logWatcher.CurrentMap,
                x = pos.X,
                y = pos.Y,
                z = pos.Z,
                fx = pos.ForwardX,
                fz = pos.ForwardZ,
                ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            });
        };
        _shotWatcher.StatusChanged += msg =>
        {
            SendToMain(new { type = "statusToast", text = msg, kind = "info" });
        };

        _logWatcher.RaidEventDetected += ev =>
        {
            SendToAll(new { type = "raidEvent", data = ev });
            if (ev.IsRaidEnd)
            {
                PostToMainDispatcher(() =>
                {
                    _overlayDismissedInRaid = false;
                    if (_overlayAutoShown)
                        HideOverlay();
                });
                _screenSync.WakeNow();
            }
            else if (_settings.Current.AutoShowOverlayInRaid)
            {
                PostToMainDispatcher(() =>
                {
                    if (_overlayDismissedInRaid) return;
                    if (_overlay is { IsVisible: true })
                        _overlay.BringToTopNoActivate();
                    else
                        ShowOverlay(autoFromRaid: true);
                });
            }
        };
        _logWatcher.SessionChanged += _ =>
        {
            SendToMain(new { type = "watchersState", data = GetWatchersState() });
        };
        _logWatcher.LogsRootAttached += newPath =>
        {
            if (!string.IsNullOrWhiteSpace(newPath) &&
                !SettingsService.PathsEqual(_settings.Current.LogsPath, newPath))
            {
                _settings.Update(s => s.LogsPath = newPath);
                SendToAll(new { type = "settingsUpdated", data = _settings.Current });
            }
            SendToMain(new { type = "watchersState", data = GetWatchersState() });
        };
        _logWatcher.ModeDetected += mode =>
        {
            if (!_settings.Current.AutoSwitchMode) return;
            if (string.Equals(_settings.Current.GameMode, mode, StringComparison.OrdinalIgnoreCase)) return;
            PostToMainDispatcher(() => _ = SwitchModeInternalAsync(mode, fromLog: true));
        };
        _logWatcher.PlayerLevelDetected += ApplyDetectedLevelIfMatched;
        _logWatcher.QuestEventDetected += (ev, detectedMode) =>
        {
            if (!_settings.Current.AutoSyncQuestsFromLogs) return;
            var targetMode = detectedMode is "regular" or "pve" or "pvp-season"
                ? detectedMode
                : _settings.Current.GameMode;
            var changed = _progress.ApplyQuestEvents(
                targetMode,
                new[] { (ev.TaskId, ev.Status) },
                $"Автообновление из лога ({ev.Timestamp:HH:mm:ss})");
            if (changed)
            {
                var snap = _progress.GetMode(targetMode);
                SendToAll(new { type = "progressUpdated", mode = targetMode, data = snap });
                SendToMain(new
                {
                    type = "questEvent",
                    mode = targetMode,
                    count = 1,
                    events = new[] { new { taskId = ev.TaskId, status = ev.Status } },
                    data = ev
                });
            }
        };

        _squad.MessageReceived += raw =>
        {
            SendToAll(new { type = "squadMsg", raw });
        };
        _squad.StatusChanged += msg =>
        {
            SendToMain(new { type = "squadState", state = _squad.GetState(), message = msg });
        };

        _hotkeys.OcrItemPressed += () => _ = TriggerOcrAtCursorAsync();
        _hotkeys.ToggleOverlayPressed += () => PostToMainDispatcher(ToggleOverlay);
        _hotkeys.ToggleClickThroughPressed += () => PostToMainDispatcher(() => _overlay?.ToggleClickThrough());
        _hotkeys.CenterPlayerPressed += () => SendToAll(new { type = "centerPlayer" });
        _hotkeys.ScreenSyncPressed += () => _ = _screenSync.TriggerManualScanAsync(0);

        _screenSync.StateChanged += st =>
        {
            SendToMain(new { type = "screenSyncState", data = st });
        };
        _screenSync.BatchApplied += b =>
        {
            if (b.Items.Count > 0)
            {
                var snap = _progress.GetMode(b.Mode);
                SendToAll(new { type = "progressUpdated", mode = b.Mode, data = snap });
                _ = _squad.BroadcastAsync(new
                {
                    kind = "quests",
                    peerId = _squad.PeerId,
                    nickname = _settings.Current.Nickname,
                    mode = b.Mode,
                    activeTasks = snap.ActiveTasks.ToList(),
                    ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                });
            }
            if (b.LevelChanged)
                SendToAll(new { type = "settingsUpdated", data = _settings.Current });

            SendToMain(new
            {
                type = "screenSyncApplied",
                batchId = b.BatchId,
                mode = b.Mode,
                screen = b.Screen,
                summary = b.Summary,
                tasksAddedActive = b.TasksAddedActive,
                tasksCompleted = b.TasksCompleted,
                tasksFailed = b.TasksFailed,
                skippedAmbiguous = b.SkippedAmbiguous,
                levelBefore = b.LevelBefore,
                levelAfter = b.LevelAfter,
                levelChanged = b.LevelChanged,
                canUndo = b.CanUndo,
                items = b.Items
            });
        };
        _screenSync.ManualScanFinished += r =>
        {
            SendToMain(new
            {
                type = "screenSyncManualResult",
                ok = r.Ok,
                screen = r.Screen,
                message = r.Message,
                blackFrame = r.BlackFrame
            });
        };
        _screenSync.PreviewReady += prev =>
        {
            SendToMain(new { type = "screenSyncPreview", data = prev });
        };
    }

    private void PostToMainDispatcher(Action action)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        _ = Dispatcher.BeginInvoke(action);
    }

    private string ResolveLogsRoot()
    {
        _settings.AutoDetectPathsIfMissing();
        return _settings.Current.LogsPath;
    }

    private void StartWatchers()
    {
        _shotWatcher.AutoDelete = _settings.Current.AutoDeleteScreenshots;
        _shotWatcher.Start(_settings.Current.ScreenshotsPath);
        _logWatcher.Start(_settings.Current.LogsPath, ResolveLogsRoot);
    }

    private async Task InitWebViewAsync()
    {
        try
        {
            var userDataDir = Path.Combine(_settings.AppDataDir, "WebView2Main");
            Directory.CreateDirectory(userDataDir);
            var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
            await MainWebView.EnsureCoreWebView2Async(env);

            var uiDir = Path.Combine(AppContext.BaseDirectory, "ui");
            MainWebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                "raidcmd.local", uiDir, CoreWebView2HostResourceAccessKind.Allow);
            MainWebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                "raidcmd-cache.local", _settings.CacheDir, CoreWebView2HostResourceAccessKind.Allow);

            MainWebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
#if DEBUG
            MainWebView.CoreWebView2.Settings.AreDevToolsEnabled = true;
#else
            MainWebView.CoreWebView2.Settings.AreDevToolsEnabled = false;
#endif

            MainWebView.CoreWebView2.WebMessageReceived += OnWebMessage;
            MainWebView.CoreWebView2.NavigationStarting += (_, e) =>
            {
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var u))
                {
                    e.Cancel = true;
                    return;
                }
                if (u.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
                    u.Host.Equals("raidcmd.local", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
                e.Cancel = true;
                if (e.IsUserInitiated && (u.Scheme == "https" || u.Scheme == "http"))
                {
                    try { Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); }
                    catch (Exception ex) { Debug.WriteLine($"External nav open failed: {ex.Message}"); }
                }
            };
            MainWebView.CoreWebView2.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                try
                {
                    if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) &&
                        (u.Scheme == "https" || u.Scheme == "http"))
                    {
                        Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"NewWindowRequested open failed: {ex.Message}");
                }
            };
            MainWebView.CoreWebView2.NavigationCompleted += (_, _) =>
            {
                _webReady = true;
                BootOverlay.Visibility = Visibility.Collapsed;
            };

            MainWebView.Source = new Uri("https://raidcmd.local/index.html");
        }
        catch (Exception ex)
        {
            BootStatus.Text = $"Ошибка WebView2: {ex.Message}";
        }
    }

    private async Task TriggerOcrAtCursorAsync()
    {
        if (!_settings.Current.EnableOcrHotkey) return;
        try
        {
            var cursor = System.Windows.Forms.Cursor.Position;
            bool wasPopupVisible = false;
            await Dispatcher.InvokeAsync(() =>
            {
                if (_itemPopup is { IsVisible: true })
                {
                    wasPopupVisible = true;
                    _itemPopup.Hide();
                }
            });
            if (wasPopupVisible)
                await Task.Delay(45);

            var mode = _settings.Current.GameMode;
            var progressSnapshot = _progress.GetMode(mode);
            var (card, raw) = await _ocr.CaptureAndRecognizeAsync(_settings.CacheDir, mode, progressSnapshot, cursor);
            if (card == null && string.Equals(raw, ItemOcrService.NotEftForegroundMessage, StringComparison.Ordinal))
            {
                System.Diagnostics.Debug.WriteLine($"F7 skipped: {raw}");
                SendToMain(new { type = "statusToast", text = raw, kind = "info" });
                return;
            }

            PostToMainDispatcher(() =>
            {
                _itemPopup ??= new ItemPopupWindow();
                if (card != null) _itemPopup.ShowCard(card, cursor);
                else _itemPopup.ShowNotFound(raw, cursor);
            });
            SendToMain(new { type = "ocrResult", card, raw });
        }
        catch (Exception ex)
        {
            SendToMain(new { type = "statusToast", text = $"OCR ошибка: {ex.Message}", kind = "warn" });
        }
    }

    private async Task SwitchModeInternalAsync(string newMode, bool fromLog = false)
    {
        if (newMode is not ("regular" or "pve" or "pvp-season")) newMode = "regular";
        _settings.Update(s => s.GameMode = newMode);
        _screenSync.OnModeChanged(newMode);
        SendToAll(new
        {
            type = "modeChanged",
            mode = newMode,
            hasCache = _api.HasCache(newMode),
            progress = _progress.GetMode(newMode),
            modeCounts = GetModeCounts(),
            fromLog
        });
        if (!_api.HasCache(newMode))
            await RunDataSyncAsync(newMode);
    }

    private async void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("action", out var actEl)) return;
            var action = actEl.GetString() ?? "";

            switch (action)
            {
                case "ready":
                    if (!_webReady) _webReady = true;
                    await SendInitStateAsync();
                    break;

                case "getHotkeyStatus":
                    SendToMain(new
                    {
                        type = "hotkeyStatus",
                        statuses = _hotkeys.LastStatuses,
                        elevation = new
                        {
                            isAdmin = HotkeyService.IsRunningAsAdmin(),
                            eftNeedsAdmin = HotkeyService.IsEftConfiguredAsAdmin()
                        }
                    });
                    break;

                case "relaunchAsAdmin":
                {
                    var exePath = Environment.ProcessPath;
                    if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                    {
                        SendToMain(new { type = "statusToast", text = "Не удалось определить путь к FuckRaid.exe", kind = "warn" });
                        break;
                    }
                    var app = System.Windows.Application.Current as App;
                    app?.ReleaseSingleInstanceMutex();
                    try
                    {
                        var started = Process.Start(new ProcessStartInfo
                        {
                            FileName = exePath,
                            UseShellExecute = true,
                            Verb = "runas"
                        });
                        if (started != null)
                        {
                            PostToMainDispatcher(() =>
                            {
                                Close();
                                System.Windows.Application.Current.Shutdown();
                            });
                        }
                        else
                        {
                            app?.TryReacquireSingleInstanceMutex();
                            SendToMain(new { type = "statusToast", text = "Не удалось перезапустить от администратора", kind = "warn" });
                        }
                    }
                    catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
                    {
                        app?.TryReacquireSingleInstanceMutex();
                        SendToMain(new { type = "statusToast", text = "Перезапуск от администратора отменён", kind = "info" });
                    }
                    catch (Exception ex)
                    {
                        app?.TryReacquireSingleInstanceMutex();
                        SendToMain(new { type = "statusToast", text = $"Ошибка перезапуска: {ex.Message}", kind = "warn" });
                    }
                    break;
                }

                case "syncData":
                {
                    var mode = root.TryGetProperty("mode", out var mEl) ? (mEl.GetString() ?? _settings.Current.GameMode) : _settings.Current.GameMode;
                    await RunDataSyncAsync(mode);
                    break;
                }

                case "saveSettings":
                {
                    if (root.TryGetProperty("data", out var d))
                    {
                        var oldShot = _settings.Current.ScreenshotsPath;
                        var oldLogs = _settings.Current.LogsPath;
                        var oldTheme = _settings.Current.Theme;
                        var oldBg = _settings.Current.CustomBgColor;
                        var oldHotkeys = _settings.Current.Hotkeys.Normalized();

                        var patch = JsonSerializer.Deserialize<AppSettings>(d.GetRawText(), CaseInsensitiveOpts);
                        if (patch != null)
                        {
                            bool hasHotkeys = d.TryGetProperty("hotkeys", out _);
                            bool hasSound = d.TryGetProperty("soundPingsEnabled", out _);
                            bool hasCultEnd = d.TryGetProperty("cultistEndUtc", out _);
                            bool hasCultMode = d.TryGetProperty("cultistMode", out _);
                            bool hasLayers = d.TryGetProperty("mapLayers", out _);
                            bool hasLootFilter = d.TryGetProperty("lootCategoryFilter", out _);
                            bool hasUpdateRepo = d.TryGetProperty("updateRepo", out _);
                            bool hasAutoCheckUpdates = d.TryGetProperty("autoCheckUpdates", out _);
                            bool hasAutoSyncDataOnStart = d.TryGetProperty("autoSyncDataOnStart", out _);
                            bool hasHideoutTimers = d.TryGetProperty("hideoutTimers", out _);
                            bool hasAutoScreenSync = d.TryGetProperty("autoScreenSyncEnabled", out _);
                            bool hasScreenSyncLevel = d.TryGetProperty("screenSyncLevel", out _);
                            bool hasScreenSyncQuests = d.TryGetProperty("screenSyncQuests", out _);
                            bool hasScreenSyncToasts = d.TryGetProperty("screenSyncShowToasts", out _);
                            bool hasOnboardingDismissed = d.TryGetProperty("onboardingDismissed", out _);
                            bool hasPmcFaction = d.TryGetProperty("pmcFaction", out _);
                            bool hasUiLayout = d.TryGetProperty("uiLayout", out _);
                            bool hasAutoShowOverlayInRaid = d.TryGetProperty("autoShowOverlayInRaid", out _);
                            bool hasWinterEffectsEnabled = d.TryGetProperty("winterEffectsEnabled", out _);

                            _settings.Update(s =>
                            {
                                // GameMode MUST only be changed through setMode so caches & progress stay consistent
                                // UiSchemaVersion is owned by backend migrations and must not be overwritten by JS payloads
                                if (!string.IsNullOrWhiteSpace(patch.Theme))
                                {
                                    var t = patch.Theme.Trim().ToLowerInvariant();
                                    if (t is "ios-dark" or "midnight" or "slate" or "warm" or "sage" or "olive" or "multicam" or "metal" or "telnyashka")
                                        s.Theme = t;
                                }
                                var bg = (patch.CustomBgColor ?? "").Trim();
                                s.CustomBgColor = System.Text.RegularExpressions.Regex.IsMatch(bg, "^#[0-9a-fA-F]{6}$") ? bg : "";
                                s.Nickname = patch.Nickname ?? s.Nickname;
                                s.ScreenshotsPath = patch.ScreenshotsPath ?? "";
                                s.LogsPath = patch.LogsPath ?? "";
                                s.AutoDeleteScreenshots = patch.AutoDeleteScreenshots;
                                s.AutoSwitchMap = patch.AutoSwitchMap;
                                s.AutoSwitchFloor = patch.AutoSwitchFloor;
                                s.AutoSwitchMode = patch.AutoSwitchMode;
                                s.AutoSyncQuestsFromLogs = patch.AutoSyncQuestsFromLogs;
                                s.EnableOcrHotkey = patch.EnableOcrHotkey;
                                s.ShowBossMascot = patch.ShowBossMascot;
                                s.BossMascotId = patch.BossMascotId ?? s.BossMascotId;
                                s.ShowDancingMascot = patch.ShowDancingMascot;
                                s.CustomMascotPath = patch.CustomMascotPath ?? "";
                                s.SquadRelayUrl = patch.SquadRelayUrl ?? "";
                                s.SquadPort = patch.SquadPort > 1024 && patch.SquadPort < 65535 ? patch.SquadPort : 47651;
                                s.OverlayOpacity = Math.Clamp(patch.OverlayOpacity, 0.45, 1.0);
                                if (!string.IsNullOrWhiteSpace(patch.LastMap))
                                    s.LastMap = patch.LastMap;
                                s.PlayerLevel = Math.Clamp(patch.PlayerLevel, 1, 79);

                                if (hasSound) s.SoundPingsEnabled = patch.SoundPingsEnabled;
                                if (hasCultEnd) s.CultistEndUtc = patch.CultistEndUtc ?? "";
                                if (hasCultMode) s.CultistMode = patch.CultistMode ?? "";
                                if (hasLayers) s.MapLayers = patch.MapLayers ?? new();
                                if (hasLootFilter) s.LootCategoryFilter = patch.LootCategoryFilter ?? new();
                                if (hasUpdateRepo) s.UpdateRepo = (patch.UpdateRepo ?? "").Trim();
                                if (hasAutoCheckUpdates) s.AutoCheckUpdates = patch.AutoCheckUpdates;
                                if (hasAutoSyncDataOnStart) s.AutoSyncDataOnStart = patch.AutoSyncDataOnStart;
                                if (hasHideoutTimers) s.HideoutTimers = patch.HideoutTimers ?? new();
                                if (hasHotkeys) s.Hotkeys = (patch.Hotkeys ?? new HotkeyConfig()).Normalized();
                                if (hasAutoScreenSync) s.AutoScreenSyncEnabled = patch.AutoScreenSyncEnabled;
                                if (hasScreenSyncLevel) s.ScreenSyncLevel = patch.ScreenSyncLevel;
                                if (hasScreenSyncQuests) s.ScreenSyncQuests = patch.ScreenSyncQuests;
                                if (hasScreenSyncToasts) s.ScreenSyncShowToasts = patch.ScreenSyncShowToasts;
                                if (hasOnboardingDismissed) s.OnboardingDismissed = patch.OnboardingDismissed;
                                if (hasPmcFaction)
                                {
                                    var pf = (patch.PmcFaction ?? "").Trim().ToUpperInvariant();
                                    s.PmcFaction = pf is "USEC" or "BEAR" ? pf : "";
                                }
                                if (hasUiLayout)
                                {
                                    var ul = (patch.UiLayout ?? "").Trim().ToLowerInvariant();
                                    if (ul is "ios" or "classic")
                                        s.UiLayout = ul;
                                }
                                if (hasAutoShowOverlayInRaid)
                                    s.AutoShowOverlayInRaid = patch.AutoShowOverlayInRaid;
                                if (hasWinterEffectsEnabled)
                                    s.WinterEffectsEnabled = patch.WinterEffectsEnabled;
                            });

                            _screenSync.OnSettingsChanged();

                            _shotWatcher.AutoDelete = _settings.Current.AutoDeleteScreenshots;
                            if (!string.Equals(oldShot, _settings.Current.ScreenshotsPath, StringComparison.OrdinalIgnoreCase))
                                _shotWatcher.Start(_settings.Current.ScreenshotsPath);
                            if (!string.Equals(oldLogs, _settings.Current.LogsPath, StringComparison.OrdinalIgnoreCase))
                                _logWatcher.Start(_settings.Current.LogsPath, ResolveLogsRoot);

                            if (!oldHotkeys.SameAs(_settings.Current.Hotkeys))
                            {
                                var warnings = _hotkeys.Rebind(_settings.Current.Hotkeys);
                                UpdateHotkeyChrome();
                                if (_overlay is { IsVisible: true })
                                    _overlay.ApplyClickThrough(_settings.Current.OverlayClickThrough);
                                SendToMain(new { type = "hotkeyStatus", statuses = _hotkeys.LastStatuses });
                                foreach (var w in warnings)
                                    SendToMain(new { type = "statusToast", text = w, kind = "warn" });
                            }

                            bool themeChanged = !string.Equals(oldTheme, _settings.Current.Theme, StringComparison.OrdinalIgnoreCase) ||
                                                !string.Equals(oldBg, _settings.Current.CustomBgColor, StringComparison.OrdinalIgnoreCase);
                            if (themeChanged)
                                ApplyThemeChrome(_settings.Current.Theme, _settings.Current.CustomBgColor);

                            if (_overlay != null)
                            {
                                _overlay.Opacity = _settings.Current.OverlayOpacity;
                                if (themeChanged)
                                    _overlay.ApplyThemeChrome(_settings.Current.Theme, _settings.Current.CustomBgColor);
                            }

                            SendToOverlay(new { type = "settingsUpdated", data = _settings.Current });
                            SendToMain(new { type = "watchersState", data = GetWatchersState() });
                        }
                    }
                    break;
                }

                case "saveProgress":
                {
                    var mode = root.TryGetProperty("mode", out var mEl) ? (mEl.GetString() ?? _settings.Current.GameMode) : _settings.Current.GameMode;
                    if (root.TryGetProperty("data", out var d))
                    {
                        var mp = JsonSerializer.Deserialize<ModeProgress>(d.GetRawText(), CaseInsensitiveOpts);
                        if (mp != null)
                        {
                            var prevSnap = _progress.GetMode(mode);
                            _progress.ReplaceMode(mode, mp);
                            var snap = _progress.GetMode(mode);
                            _screenSync.OnManualProgressUpdated(mode, prevSnap, snap);
                            SendToOverlay(new { type = "progressUpdated", mode, data = snap });
                            _ = _squad.BroadcastAsync(new
                            {
                                kind = "quests",
                                peerId = _squad.PeerId,
                                nickname = _settings.Current.Nickname,
                                mode,
                                activeTasks = snap.ActiveTasks.ToList(),
                                ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                            });
                        }
                    }
                    break;
                }

                case "pickFolder":
                {
                    var target = root.TryGetProperty("target", out var tEl) ? tEl.GetString() : "screenshots";
                    using var dlg = new System.Windows.Forms.FolderBrowserDialog
                    {
                        Description = target == "logs"
                            ? "Выберите папку Logs игры Escape from Tarkov"
                            : "Выберите папку Screenshots игры Escape from Tarkov",
                        ShowNewFolderButton = false
                    };
                    var cur = target == "logs" ? _settings.Current.LogsPath : _settings.Current.ScreenshotsPath;
                    if (!string.IsNullOrEmpty(cur) && Directory.Exists(cur))
                        dlg.SelectedPath = cur;

                    if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    {
                        _settings.Update(s =>
                        {
                            if (target == "logs") s.LogsPath = dlg.SelectedPath;
                            else s.ScreenshotsPath = dlg.SelectedPath;
                        });
                        StartWatchers();
                        SendToMain(new { type = "settingsUpdated", data = _settings.Current });
                        SendToMain(new { type = "watchersState", data = GetWatchersState() });
                    }
                    break;
                }

                case "pickMascotFile":
                {
                    using var dlg = new System.Windows.Forms.OpenFileDialog
                    {
                        Title = "Выберите GIF / PNG / WebP для маскота",
                        Filter = "Изображения (*.gif;*.png;*.webp)|*.gif;*.png;*.webp"
                    };
                    if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    {
                        var ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
                        if (ext is not (".gif" or ".png" or ".webp"))
                        {
                            SendToMain(new { type = "statusToast", text = "Поддерживаются только GIF, PNG и WebP", kind = "warn" });
                            break;
                        }
                        var dst = Path.Combine(_settings.CacheDir, "custom_mascot" + ext);
                        foreach (var oldFile in Directory.EnumerateFiles(_settings.CacheDir, "custom_mascot.*"))
                        {
                            if (!string.Equals(oldFile, dst, StringComparison.OrdinalIgnoreCase))
                            {
                                try { File.Delete(oldFile); }
                                catch (Exception ex) { Debug.WriteLine($"Delete old mascot failed: {ex.Message}"); }
                            }
                        }
                        File.Copy(dlg.FileName, dst, overwrite: true);
                        var url = $"https://raidcmd-cache.local/custom_mascot{ext}?v={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
                        _settings.Update(s => s.CustomMascotPath = url);
                        SendToMain(new { type = "settingsUpdated", data = _settings.Current });
                        SendToMain(new { type = "statusToast", text = "Свой маскот загружен!", kind = "ok" });
                    }
                    break;
                }

                case "resetMascotFile":
                {
                    _settings.Update(s => s.CustomMascotPath = "");
                    SendToMain(new { type = "settingsUpdated", data = _settings.Current });
                    break;
                }

                case "autoDetectFolders":
                {
                    var oldLogs = _settings.Current.LogsPath;
                    _settings.AutoDetectPathsIfMissing(force: true);
                    _settings.Save();
                    StartWatchers();
                    SendToMain(new { type = "settingsUpdated", data = _settings.Current });
                    SendToMain(new { type = "watchersState", data = GetWatchersState() });
                    var switched = !SettingsService.PathsEqual(oldLogs, _settings.Current.LogsPath);
                    SendToMain(new
                    {
                        type = "statusToast",
                        text = switched
                            ? $"Выбрана свежая папка логов EFT: {_settings.Current.LogsPath}"
                            : "Поиск папок Escape from Tarkov завершён",
                        kind = "ok"
                    });
                    break;
                }

                case "selectLogsPath":
                {
                    var path = root.TryGetProperty("path", out var lpEl) ? (lpEl.GetString() ?? "").Trim() : "";
                    if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                    {
                        SendToMain(new { type = "statusToast", text = "Указанная папка логов EFT не существует", kind = "warn" });
                        break;
                    }
                    _settings.Update(s => s.LogsPath = path);
                    _logWatcher.Start(path, ResolveLogsRoot);
                    SendToMain(new { type = "settingsUpdated", data = _settings.Current });
                    SendToMain(new { type = "watchersState", data = GetWatchersState() });
                    await RunLogScanAsync(2, switchedLogsPath: path);
                    break;
                }

                case "scanPastLogs":
                {
                    await RunLogScanAsync(2);
                    break;
                }

                case "testOcr":
                {
                    var text = root.TryGetProperty("text", out var txtEl) ? txtEl.GetString() : "";
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        var mode = _settings.Current.GameMode;
                        _ocr.EnsureLoaded(_settings.CacheDir, mode);
                        var progressSnapshot = _progress.GetMode(mode);
                        var card = _ocr.MatchItemByText(text, progressSnapshot);
                        var cursor = System.Windows.Forms.Cursor.Position;
                        _itemPopup ??= new ItemPopupWindow();
                        if (card != null) _itemPopup.ShowCard(card, cursor);
                        else _itemPopup.ShowNotFound(text, cursor);
                        SendToMain(new { type = "ocrResult", card, raw = text });
                    }
                    else
                    {
                        await TriggerOcrAtCursorAsync();
                    }
                    break;
                }

                case "squadCloudCreate":
                {
                    var res = await _squad.JoinCloudRoomAsync(null);
                    SendToMain(new { type = "squadState", state = _squad.GetState(), result = res });
                    await BroadcastHelloAsync();
                    break;
                }

                case "squadCloudJoin":
                {
                    var room = root.TryGetProperty("room", out var rEl) ? (rEl.GetString() ?? "") : "";
                    var res = await _squad.JoinCloudRoomAsync(room);
                    SendToMain(new { type = "squadState", state = _squad.GetState(), result = res });
                    await BroadcastHelloAsync();
                    break;
                }

                case "squadHelloReply":
                {
                    await BroadcastHelloAsync();
                    break;
                }

                case "squadHost":
                {
                    var port = root.TryGetProperty("port", out var pEl) ? pEl.GetInt32() : _settings.Current.SquadPort;
                    var room = root.TryGetProperty("room", out var rEl) ? rEl.GetString() : null;
                    var res = await _squad.StartHostAsync(port, room);
                    SendToMain(new { type = "squadHostResult", result = res, state = _squad.GetState() });
                    break;
                }

                case "squadJoin":
                {
                    var url = root.TryGetProperty("url", out var uEl) ? (uEl.GetString() ?? "") : "";
                    var room = root.TryGetProperty("room", out var rEl) ? (rEl.GetString() ?? "") : "";
                    if (!SquadRelayService.IsValidWsUrl(url))
                    {
                        SendToMain(new { type = "squadState", state = _squad.GetState(), ok = false, error = "Разрешены только адреса ws:// или wss://" });
                        break;
                    }
                    var ok = await _squad.ConnectAsync(url, room);
                    if (ok)
                    {
                        _settings.Update(s => s.SquadRelayUrl = url);
                        await _squad.BroadcastAsync(new
                        {
                            kind = "hello",
                            peerId = _squad.PeerId,
                            nickname = _settings.Current.Nickname,
                            mode = _settings.Current.GameMode,
                            activeTasks = _progress.GetMode(_settings.Current.GameMode).ActiveTasks.ToList(),
                            ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                        });
                    }
                    SendToMain(new { type = "squadState", state = _squad.GetState(), ok });
                    break;
                }

                case "squadLeave":
                {
                    await _squad.LeaveAllAsync();
                    _ocr.UpdateSquadNeeds(null);
                    SendToMain(new { type = "squadState", state = _squad.GetState() });
                    break;
                }

                case "squadBroadcastPulse":
                {
                    static string TrimStr(JsonElement obj, string key, int maxLen)
                    {
                        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(key, out var el) || el.ValueKind != JsonValueKind.String)
                            return "";
                        var v = (el.GetString() ?? "").Trim();
                        return v.Length > maxLen ? v[..maxLen] : v;
                    }

                    var status = TrimStr(root, "status", 20);
                    if (status is not ("alive" or "wounded" or "looting" or "extracted")) status = "alive";
                    var mapNorm = TrimStr(root, "map", 48);
                    if (string.IsNullOrEmpty(mapNorm)) mapNorm = _settings.Current.LastMap;

                    object? gearObj = null;
                    if (root.TryGetProperty("gear", out var gEl) && gEl.ValueKind == JsonValueKind.Object)
                    {
                        gearObj = new
                        {
                            armband = TrimStr(gEl, "armband", 24),
                            helmet = TrimStr(gEl, "helmet", 40),
                            weapon = TrimStr(gEl, "weapon", 40),
                            backpack = TrimStr(gEl, "backpack", 24)
                        };
                    }

                    var neededList = new List<object>();
                    if (root.TryGetProperty("neededItems", out var niEl) && niEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var it in niEl.EnumerateArray())
                        {
                            if (neededList.Count >= 80) break;
                            var iid = TrimStr(it, "id", 40);
                            var reason = TrimStr(it, "r", 64);
                            if (iid.Length > 0) neededList.Add(new { id = iid, r = reason });
                        }
                    }

                    _lastSquadGear = gearObj;
                    _lastSquadStatus = status;
                    _lastSquadNeededItems = neededList;

                    if (_squad.IsConnected)
                    {
                        await _squad.BroadcastAsync(new
                        {
                            kind = "pulse",
                            peerId = _squad.PeerId,
                            nickname = _settings.Current.Nickname,
                            mode = _settings.Current.GameMode,
                            map = mapNorm,
                            activeTasks = _progress.GetMode(_settings.Current.GameMode).ActiveTasks.ToList(),
                            gear = gearObj,
                            status,
                            neededItems = neededList,
                            ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                        });
                    }
                    break;
                }

                case "syncSquadNeeds":
                {
                    var dict = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                    if (root.TryGetProperty("needs", out var nEl) && nEl.ValueKind == JsonValueKind.Object)
                    {
                        int count = 0;
                        foreach (var prop in nEl.EnumerateObject())
                        {
                            if (count >= 400) break;
                            if (prop.Name.Length > 48 || prop.Value.ValueKind != JsonValueKind.Array) continue;
                            var list = new List<string>();
                            foreach (var rEl in prop.Value.EnumerateArray())
                            {
                                if (rEl.ValueKind != JsonValueKind.String) continue;
                                var rs = rEl.GetString() ?? "";
                                if (!string.IsNullOrWhiteSpace(rs)) list.Add(rs);
                                if (list.Count >= 4) break;
                            }
                            if (list.Count > 0)
                            {
                                dict[prop.Name] = list;
                                count++;
                            }
                        }
                    }
                    _ocr.UpdateSquadNeeds(dict);
                    break;
                }

                case "fetchNews":
                {
                    var force = root.TryGetProperty("force", out var fEl) && fEl.ValueKind == JsonValueKind.True;
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var feed = await _news.GetFeedAsync(force);
                            SendToMain(new { type = "newsFeed", data = feed });
                        }
                        catch
                        {
                            SendToMain(new { type = "newsFeed", data = new NewsFeed { Error = "network" } });
                        }
                    });
                    break;
                }

                case "squadPing":
                {
                    var map = root.TryGetProperty("map", out var mpEl) ? mpEl.GetString() : _settings.Current.LastMap;
                    var x = root.TryGetProperty("x", out var xEl) ? xEl.GetDouble() : 0;
                    var z = root.TryGetProperty("z", out var zEl) ? zEl.GetDouble() : 0;
                    var label = root.TryGetProperty("label", out var lEl) ? lEl.GetString() : "Пинг";
                    await _squad.BroadcastAsync(new
                    {
                        kind = "ping",
                        peerId = _squad.PeerId,
                        nickname = _settings.Current.Nickname,
                        map,
                        x,
                        z,
                        label,
                        ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                    });
                    break;
                }

                case "toggleOverlay":
                    ToggleOverlay();
                    break;

                case "toggleOverlayClickThrough":
                    _overlay?.ToggleClickThrough();
                    break;

                case "overlayState":
                    if (root.TryGetProperty("map", out var mapEl))
                    {
                        var mapName = mapEl.GetString() ?? "";
                        if (!string.IsNullOrWhiteSpace(mapName))
                        {
                            _pendingLastMap = mapName;
                            _lastMapSaveTimer.Stop();
                            _lastMapSaveTimer.Start();
                        }
                        SendToOverlay(new { type = "setMap", map = mapName });
                    }
                    break;

                case "testPosition":
                {
                    var sample = root.TryGetProperty("sample", out var spEl)
                        ? spEl.GetString()
                        : "2026-12-23[01-30]_125.4, 2.8, 35.2_0.0, 0.7071, 0.0, 0.7071_1.0.0 (0).png";
                    if (ScreenshotWatcher.TryParseFilename(sample ?? "", out var pos))
                    {
                        SendToAll(new { type = "position", data = pos, isTest = true });
                    }
                    break;
                }

                case "readLatestScreenshot":
                {
                    var latest = _shotWatcher.ReadLatestExisting();
                    if (latest != null)
                        SendToAll(new { type = "position", data = latest });
                    else
                        SendToMain(new { type = "statusToast", text = "В папке скриншотов пока нет снимков с координатами EFT", kind = "warn" });
                    break;
                }

                case "fetchStatus":
                {
                    var statusJson = await _api.FetchStatusAsync();
                    SendToMain(new { type = "serverStatus", raw = statusJson });
                    break;
                }

                case "fetchPrices":
                {
                    var mode = root.TryGetProperty("mode", out var pmEl) ? (pmEl.GetString() ?? _settings.Current.GameMode) : _settings.Current.GameMode;
                    var itemId = root.TryGetProperty("itemId", out var piEl) ? (piEl.GetString() ?? "") : "";
                    _ = Task.Run(async () =>
                    {
                        var (ok, points, error) = await _api.FetchPriceHistoryAsync(mode, itemId);
                        SendToMain(new { type = "priceHistory", mode, itemId, ok, points, error });
                    });
                    break;
                }

                case "checkUpdate":
                {
                    var repo = root.TryGetProperty("repo", out var rpEl) ? (rpEl.GetString() ?? _settings.Current.UpdateRepo) : _settings.Current.UpdateRepo;
                    var silent = root.TryGetProperty("silent", out var slEl) && slEl.ValueKind == JsonValueKind.True;
                    _ = CheckAndSendUpdateAsync(repo, silent);
                    break;
                }

                case "installUpdate":
                {
                    var cached = _lastUpdateInfo;
                    if (cached == null || !cached.Ok || !cached.HasUpdate || string.IsNullOrWhiteSpace(cached.DownloadUrl))
                    {
                        SendToMain(new { type = "updateProgress", pct = 0, stage = "", done = true, ok = false, error = "Сначала выполните проверку обновлений" });
                        break;
                    }
                    var dlUrl = cached.DownloadUrl;
                    var sha = cached.Sha256;
                    _ = Task.Run(async () =>
                    {
                        var (ok, error) = await UpdateService.DownloadAndLaunchInstallerAsync(
                            dlUrl,
                            sha,
                            (pct, stage) => SendToMain(new { type = "updateProgress", pct, stage, done = false, ok = true, error = "" }));
                        if (ok)
                        {
                            SendToMain(new { type = "updateProgress", pct = 100, stage = "Перезапуск RaidHub...", done = true, ok = true, error = "" });
                            await Task.Delay(350);
                            PostToMainDispatcher(() => System.Windows.Application.Current.Shutdown());
                        }
                        else
                        {
                            SendToMain(new { type = "updateProgress", pct = 0, stage = "", done = true, ok = false, error = error ?? "Ошибка обновления" });
                        }
                    });
                    break;
                }

                case "getDiagnostics":
                {
                    var crashPath = System.IO.Path.Combine(_settings.AppDataDir, "crash.log");
                    var crashTail = "";
                    try
                    {
                        if (System.IO.File.Exists(crashPath))
                        {
                            var lines = System.IO.File.ReadAllLines(crashPath);
                            crashTail = string.Join("\n", lines.TakeLast(20));
                        }
                    }
                    catch { }
                    var user = Environment.UserName;
                    if (!string.IsNullOrWhiteSpace(user))
                        crashTail = crashTail.Replace(user, "<user>", StringComparison.OrdinalIgnoreCase);

                    SendToMain(new
                    {
                        type = "diagnostics",
                        version = SettingsService.AppVersion,
                        mode = _settings.Current.GameMode,
                        os = Environment.OSVersion.VersionString,
                        ocr = ItemOcrService.GetStatusText(),
                        screenshotsExists = !string.IsNullOrWhiteSpace(_settings.Current.ScreenshotsPath) && System.IO.Directory.Exists(_settings.Current.ScreenshotsPath),
                        logsExists = !string.IsNullOrWhiteSpace(_settings.Current.LogsPath) && System.IO.Directory.Exists(_settings.Current.LogsPath),
                        hasCache = _api.HasCache(_settings.Current.GameMode),
                        updateRepo = _settings.Current.UpdateRepo,
                        hotkeyStatuses = _hotkeys.LastStatuses,
                        uiLayout = _settings.Current.UiLayout,
                        autoShowOverlayInRaid = _settings.Current.AutoShowOverlayInRaid,
                        crashTail = crashTail.Length > 1500 ? crashTail[^1500..] : crashTail
                    });
                    break;
                }

                case "fetchQuestGuide":
                {
                    var gid = root.TryGetProperty("taskId", out var gidEl) && gidEl.ValueKind == JsonValueKind.String ? (gidEl.GetString() ?? "") : "";
                    var gName = root.TryGetProperty("name", out var gnEl) && gnEl.ValueKind == JsonValueKind.String ? (gnEl.GetString() ?? "") : "";
                    var gWiki = root.TryGetProperty("wiki", out var gwEl) && gwEl.ValueKind == JsonValueKind.String ? (gwEl.GetString() ?? "") : "";
                    var gForce = root.TryGetProperty("force", out var gfEl) && gfEl.ValueKind == JsonValueKind.True;
                    if (gName.Length > 200) gName = gName[..200];
                    if (gWiki.Length > 400) gWiki = "";
                    _ = Task.Run(async () =>
                    {
                        var g = await _guides.GetAsync(gid, gName, gWiki, gForce);
                        SendToMain(new { type = "questGuideResult", taskId = gid, data = g });
                    });
                    break;
                }

                case "fetchWikiImage":
                {
                    var key = root.TryGetProperty("key", out var kEl) ? (kEl.GetString() ?? "") : "";
                    var ruName = root.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                    var rawKey = root.TryGetProperty("rawKey", out var rkEl) ? (rkEl.GetString() ?? "") : "";
                    var mapNorm = root.TryGetProperty("map", out var mpEl) ? (mpEl.GetString() ?? "") : "";
                    var kind = root.TryGetProperty("kind", out var kdEl) ? (kdEl.GetString() ?? "extract") : "extract";
                    _ = Task.Run(async () =>
                    {
                        var res = await _wiki.LookupAsync(key, ruName, rawKey, mapNorm, kind);
                        SendToMain(new { type = "wikiImageResult", data = res });
                    });
                    break;
                }

                case "attachCustomPoiImage":
                {
                    var key = root.TryGetProperty("key", out var kEl) ? (kEl.GetString() ?? "") : "";
                    var ruName = root.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                    var mapNorm = root.TryGetProperty("map", out var mpEl) ? (mpEl.GetString() ?? "") : "";
                    var kind = root.TryGetProperty("kind", out var kdEl) ? (kdEl.GetString() ?? "extract") : "extract";
                    using var dlg = new System.Windows.Forms.OpenFileDialog
                    {
                        Title = $"Прикрепить скриншот для «{ruName}»",
                        Filter = "Изображения (*.png;*.jpg;*.jpeg;*.webp)|*.png;*.jpg;*.jpeg;*.webp"
                    };
                    if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    {
                        var res = _wiki.SaveCustomImage(key, ruName, mapNorm, kind, dlg.FileName);
                        SendToMain(new { type = "wikiImageResult", data = res });
                        SendToMain(new { type = "statusToast", text = $"Фото прикреплено к «{ruName}»!", kind = "ok" });
                    }
                    break;
                }

                case "openExternal":
                {
                    var url = root.TryGetProperty("url", out var uEl) ? uEl.GetString() : "";
                    if (!string.IsNullOrEmpty(url) && Uri.TryCreate(url, UriKind.Absolute, out var u) &&
                        (u.Scheme == "https" || u.Scheme == "http"))
                    {
                        Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
                    }
                    break;
                }

                case "setMode":
                {
                    var newMode = root.TryGetProperty("mode", out var mEl) ? mEl.GetString() ?? "regular" : "regular";
                    await SwitchModeInternalAsync(newMode, fromLog: false);
                    break;
                }

                case "screenSyncTrigger":
                {
                    var delayMs = root.TryGetProperty("delayMs", out var dlEl) && dlEl.ValueKind == JsonValueKind.Number
                        ? dlEl.GetInt32()
                        : 3000;
                    _ = _screenSync.TriggerManualScanAsync(delayMs);
                    break;
                }

                case "screenSyncPasteImage":
                {
                    var dataUrl = root.TryGetProperty("dataUrl", out var duEl) ? (duEl.GetString() ?? "") : "";
                    if (string.IsNullOrWhiteSpace(dataUrl))
                    {
                        SendToMain(new
                        {
                            type = "screenSyncManualResult",
                            ok = false,
                            screen = "",
                            message = "Буфер обмена не содержит изображение",
                            blackFrame = false
                        });
                        break;
                    }

                    const int maxDecodedBytes = 12 * 1024 * 1024;
                    const int maxBase64Chars = (16 * 1024 * 1024) + (512 * 1024); // 16.5 MB

                    var b64 = dataUrl.Trim();
                    var commaIdx = b64.IndexOf(',');
                    if (b64.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && commaIdx >= 0)
                    {
                        var meta = b64[..commaIdx];
                        if (!meta.Contains("image/", StringComparison.OrdinalIgnoreCase) ||
                            !meta.Contains(";base64", StringComparison.OrdinalIgnoreCase))
                        {
                            SendToMain(new
                            {
                                type = "screenSyncManualResult",
                                ok = false,
                                screen = "",
                                message = "Неподдерживаемый формат изображения (нужен PNG, JPEG, WebP или BMP)",
                                blackFrame = false
                            });
                            break;
                        }
                        b64 = b64[(commaIdx + 1)..].Trim();
                    }

                    if (b64.Length == 0 || b64.Length > maxBase64Chars)
                    {
                        SendToMain(new
                        {
                            type = "screenSyncManualResult",
                            ok = false,
                            screen = "",
                            message = "Изображение превышает лимит 12 МБ",
                            blackFrame = false
                        });
                        break;
                    }

                    byte[] bytes;
                    try
                    {
                        bytes = Convert.FromBase64String(b64);
                    }
                    catch
                    {
                        SendToMain(new
                        {
                            type = "screenSyncManualResult",
                            ok = false,
                            screen = "",
                            message = "Повреждённые данные изображения (base64)",
                            blackFrame = false
                        });
                        break;
                    }

                    if (bytes.Length == 0 || bytes.Length > maxDecodedBytes)
                    {
                        SendToMain(new
                        {
                            type = "screenSyncManualResult",
                            ok = false,
                            screen = "",
                            message = "Изображение превышает лимит 12 МБ",
                            blackFrame = false
                        });
                        break;
                    }

                    if (!ScreenSyncService.HasSupportedImageHeader(bytes))
                    {
                        SendToMain(new
                        {
                            type = "screenSyncManualResult",
                            ok = false,
                            screen = "",
                            message = "Неподдерживаемый формат изображения (PNG, JPEG, WebP, BMP)",
                            blackFrame = false
                        });
                        break;
                    }

                    var scanRes = await _screenSync.ScanImageBytesAsync(bytes);
                    SendToMain(new
                    {
                        type = "screenSyncManualResult",
                        ok = scanRes.Ok,
                        screen = scanRes.Screen,
                        message = scanRes.Message,
                        blackFrame = scanRes.BlackFrame
                    });
                    break;
                }

                case "screenSyncUndo":
                {
                    var batchId = root.TryGetProperty("batchId", out var biEl) ? (biEl.GetString() ?? "") : "";
                    var undoRes = _screenSync.UndoLastBatch(batchId);
                    if (undoRes.RevertedTasks > 0)
                    {
                        var snap = _progress.GetMode(undoRes.Mode);
                        SendToAll(new { type = "progressUpdated", mode = undoRes.Mode, data = snap });
                        _ = _squad.BroadcastAsync(new
                        {
                            kind = "quests",
                            peerId = _squad.PeerId,
                            nickname = _settings.Current.Nickname,
                            mode = undoRes.Mode,
                            activeTasks = snap.ActiveTasks.ToList(),
                            ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                        });
                    }
                    if (undoRes.RevertedLevel)
                        SendToAll(new { type = "settingsUpdated", data = _settings.Current });

                    SendToMain(new
                    {
                        type = "screenSyncUndone",
                        ok = undoRes.Ok,
                        batchId = undoRes.BatchId,
                        mode = undoRes.Mode,
                        revertedTasks = undoRes.RevertedTasks,
                        revertedLevel = undoRes.RevertedLevel,
                        levelAfter = undoRes.LevelAfter,
                        summary = undoRes.Summary
                    });
                    SendToMain(new { type = "screenSyncState", data = _screenSync.GetState() });
                    break;
                }

                case "getScreenSyncState":
                {
                    SendToMain(new { type = "screenSyncState", data = _screenSync.GetState() });
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            SendToMain(new { type = "statusToast", text = $"Ошибка команды: {ex.Message}", kind = "err" });
        }
    }

    private Dictionary<string, object> GetModeCounts()
    {
        var map = new Dictionary<string, object>();
        foreach (var m in new[] { "regular", "pve", "pvp-season" })
        {
            var mp = _progress.GetMode(m);
            map[m] = new
            {
                active = mp.ActiveTasks.Count,
                completed = mp.CompletedTasks.Count,
                failed = mp.FailedTasks.Count,
                total = mp.ActiveTasks.Count + mp.CompletedTasks.Count + mp.FailedTasks.Count
            };
        }
        return map;
    }

    private async Task SendInitStateAsync()
    {
        var mode = _settings.Current.GameMode;
        var hasCache = _api.HasCache(mode);
        var lastPos = _shotWatcher.ReadLatestExisting();

        SendToMain(new
        {
            type = "init",
            version = SettingsService.AppVersion,
            settings = _settings.Current,
            progress = _progress.GetMode(mode),
            modeCounts = GetModeCounts(),
            hasCache,
            watchers = GetWatchersState(),
            squad = _squad.GetState(),
            ocrStatus = ItemOcrService.GetStatusText(),
            screenSync = _screenSync.GetState(),
            hotkeyStatuses = _hotkeys.LastStatuses,
            elevation = new
            {
                isAdmin = HotkeyService.IsRunningAsAdmin(),
                eftNeedsAdmin = HotkeyService.IsEftConfiguredAsAdmin()
            },
            lastPosition = lastPos,
            appDataDir = _settings.AppDataDir
        });

        List<string> pendingHkWarnings;
        lock (_pendingHotkeyWarnings)
        {
            pendingHkWarnings = _pendingHotkeyWarnings.ToList();
            _pendingHotkeyWarnings.Clear();
        }
        foreach (var w in pendingHkWarnings)
            SendToMain(new { type = "statusToast", text = w, kind = "warn" });

        if (!string.IsNullOrWhiteSpace(_settings.PendingLogsSwitchNotice))
        {
            var notice = _settings.PendingLogsSwitchNotice;
            _settings.PendingLogsSwitchNotice = null;
            SendToMain(new { type = "statusToast", text = notice, kind = "ok" });
        }

        // Не импортируем старые логи при старте: у нового игрока должно быть 0 квестов,
        // пока он сам не запустит EFT или не проверит свежие логи вручную.

        _ = Task.Run(async () =>
        {
            var statusJson = await _api.FetchStatusAsync();
            SendToMain(new { type = "serverStatus", raw = statusJson });
        });

        if (!hasCache)
        {
            await RunDataSyncAsync(mode);
        }
        else if (_settings.Current.AutoSyncDataOnStart)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(1200);
                await RunDataSyncAsync(_settings.Current.GameMode);
            });
        }

        if (_settings.Current.AutoCheckUpdates && !string.IsNullOrWhiteSpace(_settings.Current.UpdateRepo))
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(2500);
                await CheckAndSendUpdateAsync(_settings.Current.UpdateRepo, silent: true);
            });
        }
    }

    private async Task CheckAndSendUpdateAsync(string? repo, bool silent)
    {
        var info = await UpdateService.CheckAsync(repo);
        if (info.Ok) _lastUpdateInfo = info;
        SendToMain(new
        {
            type = "updateInfo",
            silent,
            ok = info.Ok,
            hasUpdate = info.HasUpdate,
            currentVersion = info.CurrentVersion,
            latestVersion = info.LatestVersion,
            releaseUrl = info.ReleaseUrl,
            downloadUrl = info.DownloadUrl,
            assetName = info.AssetName,
            assetSize = info.AssetSize,
            sha256 = info.Sha256,
            notes = info.Notes,
            error = info.Error
        });
    }

    private async Task RunDataSyncAsync(string mode)
    {
        if (Interlocked.CompareExchange(ref _isSyncingFlag, 1, 0) != 0) return;
        try
        {
            var result = await _api.SyncModeAsync(mode, (msg, pct) =>
            {
                SendToMain(new { type = "syncProgress", message = msg, percent = pct, mode });
            });
            _ocr.Invalidate(mode);
            _screenSync.Invalidate(mode);
            _screenSync.WakeNow();
            SendToAll(new { type = "dataSynced", mode, result });
        }
        catch (Exception ex)
        {
            SendToMain(new { type = "syncError", message = ex.Message, mode });
        }
        finally
        {
            Interlocked.Exchange(ref _isSyncingFlag, 0);
        }
    }

    private void ApplyDetectedLevelIfMatched(string nick, int lvl)
    {
        var configuredNick = _settings.Current.Nickname?.Trim();
        var cleanNick = nick?.Trim();
        if (string.IsNullOrWhiteSpace(configuredNick) || string.IsNullOrWhiteSpace(cleanNick)) return;
        if (!string.Equals(cleanNick, configuredNick, StringComparison.OrdinalIgnoreCase)) return;
        if (lvl is < 1 or > 79) return;
        if (lvl == _settings.Current.PlayerLevel) return;

        _settings.Update(s => s.PlayerLevel = lvl);
        SendToAll(new { type = "settingsUpdated", data = _settings.Current });
        SendToMain(new { type = "statusToast", text = $"Уровень ЧВК обновлён из лога EFT: Ур. {lvl}", kind = "ok" });
    }

    private Task RunLogScanAsync(int maxFolders, string switchedLogsPath = "") => Task.Run(async () =>
    {
        var fallbackMode = _settings.Current.GameMode;
        string summary;
        string detectedMode;
        List<(string taskId, string status, string mode)> events = maxFolders <= 1
            ? _logWatcher.ScanLatestSessionWithMode(out summary, out detectedMode, fallbackMode)
            : _logWatcher.ScanPastLogsWithMode(out summary, out detectedMode, maxFolders, fallbackMode);

        // Switch active mode BEFORE applying events so UI matches the detected EFT session mode
        if (_settings.Current.AutoSwitchMode && !string.IsNullOrEmpty(detectedMode) &&
            detectedMode != _settings.Current.GameMode)
        {
            await Dispatcher.InvokeAsync(() => SwitchModeInternalAsync(detectedMode, fromLog: true)).Task.Unwrap();
        }

        var anyChanged = false;
        var activeModeChanged = false;
        var currentMode = _settings.Current.GameMode;
        foreach (var grp in events.GroupBy(ev => ev.mode is "regular" or "pve" or "pvp-season" ? ev.mode : currentMode))
        {
            var pairs = grp.Select(ev => (ev.taskId, ev.status)).ToList();
            var changed = _progress.ApplyQuestEvents(grp.Key, pairs, summary);
            if (changed)
            {
                anyChanged = true;
                if (grp.Key == currentMode) activeModeChanged = true;
                SendToOverlay(new { type = "progressUpdated", mode = grp.Key, data = _progress.GetMode(grp.Key) });
            }
        }

        var matchedLevel = _logWatcher.GetDetectedLevel(_settings.Current.Nickname);
        if (matchedLevel.HasValue)
            ApplyDetectedLevelIfMatched(_settings.Current.Nickname, matchedLevel.Value);

        int activeCount = events.Count(ev => ev.status == "started");
        int completedCount = events.Count(ev => ev.status == "complete");
        int failedCount = events.Count(ev => ev.status == "failed");
        string hint = events.Count == 0
            ? "В свежих логах (за последние 24 ч) нет событий квестов. EFT 1.4.0.0 пишет в push-notifications только новые принятые/выполненные задания в реальном времени и не сохраняет в .log уровень ЧВК или ранее взятые квесты."
            : "";

        var activeSnap = _progress.GetMode(currentMode);
        SendToMain(new { type = "watchersState", data = GetWatchersState() });
        SendToMain(new
        {
            type = "logScanResult",
            summary = summary + (!string.IsNullOrEmpty(detectedMode) ? $" · режим EFT: {detectedMode}" : ""),
            foundCount = events.Count,
            eventsFoundTotal = events.Count,
            activeCount,
            completedCount,
            failedCount,
            changed = anyChanged,
            activeModeChanged,
            currentMap = _logWatcher.CurrentMap,
            detectedMode,
            switchedLogsPath,
            hint,
            progress = activeSnap
        });
    });

    private object GetWatchersState()
    {
        var installs = SettingsService.DetectLogsInstallations();
        var curLogs = _settings.Current.LogsPath ?? "";
        var active = installs.FirstOrDefault(i => SettingsService.PathsEqual(i.Path, curLogs));
        if (active == null && !string.IsNullOrWhiteSpace(curLogs) && Directory.Exists(curLogs))
            active = SettingsService.InspectLogsDirectory(curLogs);

        return new
        {
            screenshotsWatching = _shotWatcher.IsWatching,
            screenshotsPath = _shotWatcher.WatchingPath,
            screenshotsExists = !string.IsNullOrEmpty(_settings.Current.ScreenshotsPath) && Directory.Exists(_settings.Current.ScreenshotsPath),
            logsWatching = _logWatcher.IsWatching,
            logsPath = _logWatcher.WatchingPath,
            logsExists = !string.IsNullOrEmpty(curLogs) && Directory.Exists(curLogs),
            currentMap = _logWatcher.CurrentMap,
            currentMode = _logWatcher.CurrentMode,
            activeLogsVersion = active?.Version ?? "",
            activeLogsLastWrite = active != null && active.LastWriteUtc > DateTime.MinValue ? active.LastWriteUtc.ToString("o") : "",
            logsInstallations = installs.Select(i => new
            {
                path = i.Path,
                version = i.Version,
                lastWriteUtc = i.LastWriteUtc > DateTime.MinValue ? i.LastWriteUtc.ToString("o") : "",
                sessionName = i.SessionName,
                isActive = SettingsService.PathsEqual(i.Path, curLogs)
            }).ToList()
        };
    }

    private async Task BroadcastHelloAsync()
    {
        if (!_squad.IsConnected) return;
        await _squad.BroadcastAsync(new
        {
            kind = "hello",
            peerId = _squad.PeerId,
            nickname = _settings.Current.Nickname,
            mode = _settings.Current.GameMode,
            map = string.IsNullOrEmpty(_logWatcher.CurrentMap) ? _settings.Current.LastMap : _logWatcher.CurrentMap,
            activeTasks = _progress.GetMode(_settings.Current.GameMode).ActiveTasks.ToList(),
            gear = _lastSquadGear,
            status = _lastSquadStatus,
            neededItems = _lastSquadNeededItems,
            ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        });
        if (_shotWatcher.LastPosition is { } pos)
        {
            await _squad.BroadcastAsync(new
            {
                kind = "pos",
                peerId = _squad.PeerId,
                nickname = _settings.Current.Nickname,
                map = string.IsNullOrEmpty(_logWatcher.CurrentMap) ? _settings.Current.LastMap : _logWatcher.CurrentMap,
                x = pos.X, y = pos.Y, z = pos.Z, fx = pos.ForwardX, fz = pos.ForwardZ,
                ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            });
        }
    }

    public void ApplyThemeChrome(string? theme, string? customBgColor)
    {
        var p = OverlayWindow.ResolveThemeChrome(theme, customBgColor);
        var bgBrush = new System.Windows.Media.SolidColorBrush(p.Bg);
        var headBrush = new System.Windows.Media.SolidColorBrush(p.Head);
        var lineBrush = new System.Windows.Media.SolidColorBrush(p.HeaderLine);
        var textBrush = new System.Windows.Media.SolidColorBrush(p.Text);
        var mutedBrush = new System.Windows.Media.SolidColorBrush(p.Muted);
        var accentBrush = new System.Windows.Media.SolidColorBrush(p.Accent);

        double accentLum = (0.2126 * p.Accent.R + 0.7152 * p.Accent.G + 0.0722 * p.Accent.B) / 255.0;
        var badgeFg = accentLum > 0.60
            ? System.Windows.Media.Color.FromRgb(0x11, 0x13, 0x18)
            : System.Windows.Media.Colors.White;

        Background = bgBrush;
        RootBorder.Background = bgBrush;
        RootBorder.BorderBrush = new System.Windows.Media.SolidColorBrush(p.Border);
        TitleBar.Background = headBrush;
        TitleBar.BorderBrush = lineBrush;
        BrandBadge.Background = accentBrush;
        BrandLetter.Foreground = new System.Windows.Media.SolidColorBrush(badgeFg);
        BrandTitle.Foreground = textBrush;
        HotkeyHint.Foreground = mutedBrush;
        BootOverlay.Background = bgBrush;
        BootTitle.Foreground = textBrush;
        BootStatus.Foreground = mutedBrush;
        MinBtn.Foreground = mutedBrush;
        MaxBtn.Foreground = mutedBrush;
        CloseBtn.Foreground = mutedBrush;

        Resources["PillBgBrush"] = new System.Windows.Media.SolidColorBrush(p.IsLight
            ? System.Windows.Media.Color.FromArgb(0x0E, 0x00, 0x00, 0x00)
            : System.Windows.Media.Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
        Resources["PillBorderBrush"] = new System.Windows.Media.SolidColorBrush(p.IsLight
            ? System.Windows.Media.Color.FromArgb(0x18, 0x00, 0x00, 0x00)
            : System.Windows.Media.Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
        Resources["PillHoverBrush"] = new System.Windows.Media.SolidColorBrush(p.IsLight
            ? System.Windows.Media.Color.FromArgb(0x1A, 0x00, 0x00, 0x00)
            : System.Windows.Media.Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
        Resources["PillPressedBrush"] = new System.Windows.Media.SolidColorBrush(p.IsLight
            ? System.Windows.Media.Color.FromArgb(0x28, 0x00, 0x00, 0x00)
            : System.Windows.Media.Color.FromArgb(0x32, 0xFF, 0xFF, 0xFF));
        Resources["ChromeHoverBrush"] = new System.Windows.Media.SolidColorBrush(p.IsLight
            ? System.Windows.Media.Color.FromArgb(0x14, 0x00, 0x00, 0x00)
            : System.Windows.Media.Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
        Resources["ChromePressedBrush"] = new System.Windows.Media.SolidColorBrush(p.IsLight
            ? System.Windows.Media.Color.FromArgb(0x22, 0x00, 0x00, 0x00)
            : System.Windows.Media.Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));

        OcrBtn.Foreground = mutedBrush;
        OcrBtn.SetResourceReference(BackgroundProperty, "PillBgBrush");
        OcrBtn.SetResourceReference(BorderBrushProperty, "PillBorderBrush");
        UpdateOverlayButtonStyle(p, _overlay is { IsVisible: true });

        try
        {
            MainWebView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, p.Bg.R, p.Bg.G, p.Bg.B);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"MainWebView DefaultBackgroundColor failed: {ex.Message}");
        }
    }

    private void UpdateOverlayButtonStyle(OverlayWindow.ThemeChromePalette p, bool active)
    {
        if (active)
        {
            OverlayBtn.Foreground = new System.Windows.Media.SolidColorBrush(p.Accent);
            OverlayBtn.Background = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromArgb(0x24, p.Accent.R, p.Accent.G, p.Accent.B));
            OverlayBtn.BorderBrush = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromArgb(0x66, p.Accent.R, p.Accent.G, p.Accent.B));
        }
        else
        {
            OverlayBtn.Foreground = new System.Windows.Media.SolidColorBrush(p.Muted);
            OverlayBtn.SetResourceReference(BackgroundProperty, "PillBgBrush");
            OverlayBtn.SetResourceReference(BorderBrushProperty, "PillBorderBrush");
        }
    }

    private void UpdateHotkeyChrome()
    {
        var hk = _settings.Current.Hotkeys.Normalized();
        HotkeyHint.Text = (hk.ScreenSync == "F6" && hk.Ocr == "F7" && hk.Overlay == "F8" && hk.ClickThrough == "F9" && hk.Center == "F10")
            ? "F6–F10 · Ctrl+K"
            : $"{hk.ScreenSync} · {hk.Ocr} · {hk.Overlay} · {hk.ClickThrough} · {hk.Center} · Ctrl+K";
        OcrBtn.Content = $"OCR · {hk.Ocr}";
        OcrBtn.ToolTip = $"Распознать предмет под курсором ({hk.Ocr})";
        OverlayBtn.Content = $"Мини-карта · {hk.Overlay}";
        OverlayBtn.ToolTip = $"Показать / скрыть мини-карту поверх игры ({hk.Overlay})";
    }

    private void ToggleOverlay()
    {
        if (_overlay is { IsVisible: true })
        {
            if (_logWatcher.IsInRaid)
                _overlayDismissedInRaid = true;
            HideOverlay();
            return;
        }
        _overlayDismissedInRaid = false;
        ShowOverlay(autoFromRaid: false);
    }

    private void HideOverlay()
    {
        _overlayAutoShown = false;
        var palette = OverlayWindow.ResolveThemeChrome(_settings.Current.Theme, _settings.Current.CustomBgColor);
        if (_overlay is { IsVisible: true })
            _overlay.Hide();
        _settings.Update(s => s.OverlayEnabled = false);
        UpdateOverlayButtonStyle(palette, false);
    }

    private void ShowOverlay(bool autoFromRaid)
    {
        var palette = OverlayWindow.ResolveThemeChrome(_settings.Current.Theme, _settings.Current.CustomBgColor);
        if (_overlay is { IsVisible: true })
        {
            if (!autoFromRaid)
                _overlayAutoShown = false;
            _overlay.BringToTopNoActivate();
            return;
        }

        _overlayAutoShown = autoFromRaid;

        // Always re-enable click interactivity when opening the mini-map so users are never trapped in click-through
        _settings.Update(s =>
        {
            s.OverlayEnabled = true;
            s.OverlayClickThrough = false;
        });

        if (_overlay == null)
        {
            _overlay = new OverlayWindow(_settings);
            _overlay.HiddenByUser += () =>
            {
                _overlayAutoShown = false;
                if (_logWatcher.IsInRaid)
                    _overlayDismissedInRaid = true;
            };
            _overlay.IsVisibleChanged += (_, _) =>
            {
                var visible = _overlay is { IsVisible: true };
                if (!visible)
                    _overlayAutoShown = false;
                if (!Dispatcher.HasShutdownStarted)
                {
                    var curPalette = OverlayWindow.ResolveThemeChrome(_settings.Current.Theme, _settings.Current.CustomBgColor);
                    UpdateOverlayButtonStyle(curPalette, visible);
                }
            };
            _overlay.Closed += (_, _) =>
            {
                _overlayAutoShown = false;
                _overlay = null;
                if (!Dispatcher.HasShutdownStarted)
                {
                    var curPalette = OverlayWindow.ResolveThemeChrome(_settings.Current.Theme, _settings.Current.CustomBgColor);
                    UpdateOverlayButtonStyle(curPalette, false);
                }
            };
        }

        _overlay.ApplyThemeChrome(_settings.Current.Theme, _settings.Current.CustomBgColor);
        _overlay.ApplyClickThrough(false);
        _overlay.Show();
        _overlay.BringToTopNoActivate();
        UpdateOverlayButtonStyle(palette, true);

        var hk = _settings.Current.Hotkeys.Normalized();
        _overlay.SendJson(new
        {
            type = "initOverlay",
            mode = _settings.Current.GameMode,
            map = _settings.Current.LastMap,
            theme = _settings.Current.Theme,
            customBgColor = _settings.Current.CustomBgColor,
            progress = _progress.GetMode(_settings.Current.GameMode),
            lastPosition = _shotWatcher.LastPosition,
            overlayKey = hk.Overlay,
            clickThroughKey = hk.ClickThrough
        });
        SendToMain(new
        {
            type = "statusToast",
            text = autoFromRaid
                ? $"Рейд начался — мини-карта открыта ({hk.Overlay} скрыть)"
                : $"Мини-карта открыта — {hk.Overlay} скрыть · {hk.ClickThrough} прокликивание",
            kind = "info"
        });
    }

    private void SendToAll(object payload)
    {
        SendToMain(payload);
        SendToOverlay(payload);
    }

    private void SendToMain(object payload)
    {
        var json = JsonSerializer.Serialize(payload, CamelOpts);
        PostToMainDispatcher(() =>
        {
            if (_webReady && MainWebView.CoreWebView2 != null)
            {
                try { MainWebView.CoreWebView2.PostWebMessageAsJson(json); }
                catch (Exception ex) { Debug.WriteLine($"SendToMain failed: {ex.Message}"); }
            }
        });
    }

    private void SendToOverlay(object payload)
    {
        if (_overlay is { IsVisible: true } ov)
        {
            ov.SendJson(payload);
        }
    }

    private void OcrBtn_Click(object sender, RoutedEventArgs e) => _ = TriggerOcrAtCursorAsync();
    private void OverlayBtn_Click(object sender, RoutedEventArgs e) => ToggleOverlay();
    private void MinBtn_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaxBtn_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();
}
