using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using RaidCommand.Services;

namespace RaidCommand;

public partial class OverlayWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x20;
    private const int WS_EX_LAYERED = 0x80000;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

    private static readonly JsonSerializerOptions CamelOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly SettingsService _settings;
    private readonly Queue<string> _pendingMessages = new();
    private readonly DispatcherTimer _saveTimer;
    private bool _initialized;
    private bool _pageReady;
    private bool _clickThrough;
    private string _activeBorderHex = "#C4A665";

    public OverlayWindow(SettingsService settings)
    {
        _settings = settings;
        InitializeComponent();

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            SaveBoundsImmediate();
        };

        Width = Math.Clamp(_settings.Current.OverlayWidth, 220, 900);
        Height = Math.Clamp(_settings.Current.OverlayHeight, 220, 900);
        var (safeLeft, safeTop) = ClampToScreens(_settings.Current.OverlayLeft, _settings.Current.OverlayTop, Width, Height);
        Left = safeLeft;
        Top = safeTop;
        Opacity = Math.Clamp(_settings.Current.OverlayOpacity, 0.25, 1.0);
        _clickThrough = _settings.Current.OverlayClickThrough;

        ApplyThemeChrome(_settings.Current.Theme, _settings.Current.CustomBgColor);

        Loaded += async (_, _) =>
        {
            var (l, t) = ClampToScreens(Left, Top, Width, Height);
            Left = l;
            Top = t;
            ApplyClickThrough(_clickThrough);
            await InitWebViewAsync();
        };
        LocationChanged += (_, _) => ScheduleSaveBounds();
        SizeChanged += (_, _) => ScheduleSaveBounds();
        Closed += (_, _) => _saveTimer.Stop();
    }

    private (double left, double top) ClampToScreens(double desiredLeft, double desiredTop, double w, double h)
    {
        try
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            if (screens.Length == 0) return (desiredLeft, desiredTop);

            double sx = 1.0, sy = 1.0;
            var src = PresentationSource.FromVisual(this);
            if (src?.CompositionTarget != null)
            {
                var m = src.CompositionTarget.TransformFromDevice;
                sx = m.M11;
                sy = m.M22;
            }
            else
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                if (dpi.DpiScaleX > 0) sx = 1.0 / dpi.DpiScaleX;
                if (dpi.DpiScaleY > 0) sy = 1.0 / dpi.DpiScaleY;
            }

            var winRect = new Rect(desiredLeft, desiredTop, w, h);
            foreach (var scr in screens)
            {
                var wa = scr.WorkingArea;
                var r = new Rect(wa.Left * sx, wa.Top * sy, wa.Width * sx, wa.Height * sy);
                var inter = Rect.Intersect(winRect, r);
                if (!inter.IsEmpty && inter.Width >= 80 && inter.Height >= 40)
                    return (desiredLeft, desiredTop);
            }

            var primary = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea ?? screens[0].WorkingArea;
            double pl = primary.Left * sx + 24;
            double pt = primary.Top * sy + 24;
            return (pl, pt);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"OverlayWindow.ClampToScreens failed: {ex.Message}");
            return (desiredLeft, desiredTop);
        }
    }

    public void ApplyThemeChrome(string? theme, string? customBgColor)
    {
        var (bgHex, headHex, borderHex, accentHex) = (theme ?? "olive").ToLowerInvariant() switch
        {
            "multicam" => ("#13110D", "#1B1712", "#41372A", "#D4B46A"),
            "metal" => ("#111316", "#181B20", "#323842", "#C9A96A"),
            "telnyashka" => ("#0C1318", "#111B24", "#273A49", "#78B2D4"),
            _ => ("#0A0F0C", "#101713", "#2B3A30", "#C4A665")
        };

        if (!string.IsNullOrWhiteSpace(customBgColor) && TryParseHexColor(customBgColor, out var customCol))
        {
            bgHex = $"#{customCol.R:X2}{customCol.G:X2}{customCol.B:X2}";
            var hR = (byte)Math.Min(255, customCol.R + 10);
            var hG = (byte)Math.Min(255, customCol.G + 10);
            var hB = (byte)Math.Min(255, customCol.B + 10);
            headHex = $"#{hR:X2}{hG:X2}{hB:X2}";
        }

        _activeBorderHex = accentHex;
        if (TryParseHexColor(bgHex, out var bgCol))
        {
            OverlayBorder.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xE0, bgCol.R, bgCol.G, bgCol.B));
            try
            {
                OverlayWebView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, bgCol.R, bgCol.G, bgCol.B);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"OverlayWebView DefaultBackgroundColor failed: {ex.Message}");
            }
        }
        if (TryParseHexColor(headHex, out var headCol))
            OverlayHeader.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xF0, headCol.R, headCol.G, headCol.B));
        if (TryParseHexColor(borderHex, out var brdCol))
            OverlayHeader.BorderBrush = new SolidColorBrush(brdCol);
        if (!_clickThrough && TryParseHexColor(accentHex, out var accCol))
            OverlayBorder.BorderBrush = new SolidColorBrush(accCol);
    }

    private static bool TryParseHexColor(string? raw, out System.Windows.Media.Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        try
        {
            var s = raw.Trim();
            if (!s.StartsWith('#')) s = "#" + s;
            if (s.Length is not (4 or 7 or 9)) return false;
            var obj = System.Windows.Media.ColorConverter.ConvertFromString(s);
            if (obj is System.Windows.Media.Color c) { color = c; return true; }
        }
        catch { }
        return false;
    }

    private void ScheduleSaveBounds()
    {
        if (!_initialized) return;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveBoundsImmediate()
    {
        if (!_initialized) return;
        _settings.Update(s =>
        {
            s.OverlayLeft = Left;
            s.OverlayTop = Top;
            s.OverlayWidth = Width;
            s.OverlayHeight = Height;
            s.OverlayOpacity = Opacity;
            s.OverlayClickThrough = _clickThrough;
        });
    }

    private async Task InitWebViewAsync()
    {
        if (_initialized) return;
        try
        {
            var userDataDir = Path.Combine(_settings.AppDataDir, "WebView2Overlay");
            Directory.CreateDirectory(userDataDir);
            var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
            await OverlayWebView.EnsureCoreWebView2Async(env);

            var uiDir = Path.Combine(AppContext.BaseDirectory, "ui");
            OverlayWebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                "raidcmd.local", uiDir, CoreWebView2HostResourceAccessKind.Allow);
            OverlayWebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                "raidcmd-cache.local", _settings.CacheDir, CoreWebView2HostResourceAccessKind.Allow);

#if DEBUG
            OverlayWebView.CoreWebView2.Settings.AreDevToolsEnabled = true;
#else
            OverlayWebView.CoreWebView2.Settings.AreDevToolsEnabled = false;
#endif
            OverlayWebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            OverlayWebView.CoreWebView2.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) &&
                    (uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
                     uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)))
                {
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
                    catch (Exception ex) { Debug.WriteLine($"Overlay NewWindow open failed: {ex.Message}"); }
                }
            };

            OverlayWebView.CoreWebView2.WebMessageReceived += (_, e) =>
            {
                try
                {
                    using var doc = JsonDocument.Parse(e.WebMessageAsJson);
                    if (doc.RootElement.TryGetProperty("action", out var actEl) &&
                        actEl.GetString() == "overlayReady")
                    {
                        _pageReady = true;
                        FlushPendingMessages();
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"OverlayWindow WebMessage error: {ex.Message}");
                }
            };

            OverlayWebView.CoreWebView2.NavigationCompleted += (_, _) =>
            {
                _pageReady = true;
                FlushPendingMessages();
            };

            OverlayWebView.Source = new Uri("https://raidcmd.local/index.html?mode=overlay");
            _initialized = true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"OverlayWindow InitWebView failed: {ex.Message}");
        }
    }

    private void FlushPendingMessages()
    {
        if (OverlayWebView.CoreWebView2 == null) return;
        while (_pendingMessages.Count > 0)
        {
            var msg = _pendingMessages.Dequeue();
            try
            {
                OverlayWebView.CoreWebView2.PostWebMessageAsJson(msg);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"OverlayWindow flush failed: {ex.Message}");
                break;
            }
        }
    }

    public void SendJson(object payload)
    {
        var json = JsonSerializer.Serialize(payload, CamelOpts);
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;

        _ = Dispatcher.BeginInvoke(() =>
        {
            if (_initialized && _pageReady && OverlayWebView.CoreWebView2 != null)
            {
                try
                {
                    OverlayWebView.CoreWebView2.PostWebMessageAsJson(json);
                    return;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"OverlayWindow PostWebMessage failed: {ex.Message}");
                }
            }
            EnqueuePending(json);
        });
    }

    private void EnqueuePending(string json)
    {
        if (_pendingMessages.Count >= 64)
            _pendingMessages.Dequeue();
        _pendingMessages.Enqueue(json);
    }

    public void ToggleClickThrough()
    {
        _clickThrough = !_clickThrough;
        ApplyClickThrough(_clickThrough);
        _settings.Update(s => s.OverlayClickThrough = _clickThrough);
    }

    public void ApplyClickThrough(bool enable)
    {
        _clickThrough = enable;
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        var ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        if (enable)
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_LAYERED | WS_EX_TRANSPARENT);
        else
            SetWindowLong(hwnd, GWL_EXSTYLE, (ex | WS_EX_LAYERED) & ~WS_EX_TRANSPARENT);

        var hk = _settings.Current.Hotkeys.Normalized();
        var ovKey = hk.Overlay;
        var ctKey = hk.ClickThrough;

        OverlayTitle.Text = enable
            ? $"ПРОКЛИК ({ctKey} — вернуть клики)"
            : $"МИНИ-КАРТА · {ovKey} скрыть · {ctKey} клик";

        ClickThroughBtn.Content = enable ? "🔒" : "🔓";
        ClickThroughBtn.ToolTip = enable
            ? $"Выключить прокликивание ({ctKey})"
            : $"Прокликивание ({ctKey})";
        CloseBtn.ToolTip = $"Скрыть ({ovKey})";

        if (enable)
        {
            OverlayBorder.BorderBrush = System.Windows.Media.Brushes.Transparent;
            ClickThroughFrame.Visibility = Visibility.Visible;
        }
        else
        {
            ClickThroughFrame.Visibility = Visibility.Collapsed;
            if (TryParseHexColor(_activeBorderHex, out var accCol))
                OverlayBorder.BorderBrush = new SolidColorBrush(accCol);
        }

        SendJson(new
        {
            type = "overlayClickThrough",
            enabled = enable,
            overlayKey = ovKey,
            clickThroughKey = ctKey
        });
    }

    private void ClickThroughBtn_Click(object sender, RoutedEventArgs e) => ToggleClickThrough();

    private void DragBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed && !_clickThrough)
            DragMove();
    }

    private void OpacityDown_Click(object sender, RoutedEventArgs e)
    {
        Opacity = Math.Max(0.3, Opacity - 0.1);
        ScheduleSaveBounds();
    }

    private void OpacityUp_Click(object sender, RoutedEventArgs e)
    {
        Opacity = Math.Min(1.0, Opacity + 0.1);
        ScheduleSaveBounds();
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        _settings.Update(s => s.OverlayEnabled = false);
    }
}
