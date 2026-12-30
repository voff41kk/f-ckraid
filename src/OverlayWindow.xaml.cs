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
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_LAYERED = 0x80000;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    public event Action? HiddenByUser;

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
    private System.Windows.Media.Color _activeBorderColor = System.Windows.Media.Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF);

    internal readonly record struct ThemeChromePalette(
        System.Windows.Media.Color Bg,
        System.Windows.Media.Color Head,
        System.Windows.Media.Color Border,
        System.Windows.Media.Color Accent,
        System.Windows.Media.Color Text,
        System.Windows.Media.Color Muted,
        System.Windows.Media.Color OverlayBorder,
        System.Windows.Media.Color HeaderLine,
        System.Windows.Media.Color CloseGlyph,
        bool IsLight,
        bool IsLegacy);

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
        Opacity = Math.Clamp(_settings.Current.OverlayOpacity, 0.45, 1.0);
        _clickThrough = _settings.Current.OverlayClickThrough;

        ApplyThemeChrome(_settings.Current.Theme, _settings.Current.CustomBgColor);
        SourceInitialized += (_, _) => ApplyNoActivateStyle();

        Loaded += async (_, _) =>
        {
            var (l, t) = ClampToScreens(Left, Top, Width, Height);
            Left = l;
            Top = t;
            ApplyClickThrough(_clickThrough);
            BringToTopNoActivate();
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

    internal static ThemeChromePalette ResolveThemeChrome(string? theme, string? customBgColor)
    {
        var key = (theme ?? "untar-winter").Trim().ToLowerInvariant();
        var (bgHex, headHex, borderHex, accentHex, textHex, mutedHex, lightAccentHex, isLegacy) = key switch
        {
            "untar-winter" => ("#070D16", "#0D1829", "#244366", "#38BDF8", "#F1F7FF", "#8BA9C7", "#0284C7", false),
            "ios-dark" => ("#0A0B0F", "#12141C", "#2A2E3A", "#5EA0FF", "#F5F6FA", "#8E95A6", "#007AFF", false),
            "midnight" => ("#070B14", "#0D1322", "#24304A", "#6E9EFF", "#F3F6FF", "#8E9BB8", "#325AD4", false),
            "slate" => ("#101318", "#171B22", "#2D3440", "#7FB5E6", "#F2F4F8", "#9AA3B2", "#2C6BA0", false),
            "warm" => ("#12100E", "#1B1714", "#352E28", "#FF9F0A", "#F7F4EE", "#A89E92", "#C97300", false),
            "sage" => ("#0C1210", "#131B18", "#27352F", "#34C759", "#F2F7F4", "#92A69B", "#1F8A3D", false),
            "olive" => ("#0A0F0C", "#101713", "#2B3A30", "#C4A665", "#EDF2ED", "#97A49A", "#8A6D2F", true),
            "multicam" => ("#13110D", "#1B1712", "#41372A", "#D4B46A", "#F2EDE4", "#A89E8E", "#94742E", true),
            "metal" => ("#111316", "#181B20", "#323842", "#C9A96A", "#ECEFF4", "#949BA6", "#856B2D", true),
            "telnyashka" => ("#0C1318", "#111B24", "#273A49", "#78B2D4", "#EDF4F8", "#8FA5B5", "#236B94", true),
            _ => ("#070D16", "#0D1829", "#244366", "#38BDF8", "#F1F7FF", "#8BA9C7", "#0284C7", false)
        };

        TryParseHexColor(bgHex, out var bg);
        TryParseHexColor(headHex, out var head);
        TryParseHexColor(borderHex, out var border);
        TryParseHexColor(accentHex, out var accent);
        TryParseHexColor(textHex, out var text);
        TryParseHexColor(mutedHex, out var muted);

        bool isLight = false;
        if (!string.IsNullOrWhiteSpace(customBgColor) && TryParseHexColor(customBgColor, out var rawCustom))
        {
            var customCol = System.Windows.Media.Color.FromRgb(rawCustom.R, rawCustom.G, rawCustom.B);
            double lum = 0.299 * customCol.R + 0.587 * customCol.G + 0.114 * customCol.B;
            isLight = lum > 130.0;
            bg = customCol;
            if (isLight)
            {
                int delta = lum < 205.0 ? 14 : -10;
                head = System.Windows.Media.Color.FromRgb(
                    (byte)Math.Clamp(customCol.R + delta, 0, 255),
                    (byte)Math.Clamp(customCol.G + delta, 0, 255),
                    (byte)Math.Clamp(customCol.B + delta, 0, 255));
                border = System.Windows.Media.Color.FromRgb(
                    (byte)Math.Max(0, customCol.R - 36),
                    (byte)Math.Max(0, customCol.G - 36),
                    (byte)Math.Max(0, customCol.B - 36));
                text = System.Windows.Media.Color.FromRgb(0x16, 0x18, 0x1D);
                muted = System.Windows.Media.Color.FromRgb(0x3C, 0x42, 0x50);
                TryParseHexColor(lightAccentHex, out accent);
            }
            else
            {
                head = System.Windows.Media.Color.FromRgb(
                    (byte)Math.Min(255, customCol.R + 9),
                    (byte)Math.Min(255, customCol.G + 9),
                    (byte)Math.Min(255, customCol.B + 9));
                border = System.Windows.Media.Color.FromRgb(
                    (byte)Math.Min(255, customCol.R + 28),
                    (byte)Math.Min(255, customCol.G + 28),
                    (byte)Math.Min(255, customCol.B + 28));
            }
        }

        var overlayBorder = isLight
            ? System.Windows.Media.Color.FromArgb(0x26, 0x00, 0x00, 0x00)
            : isLegacy
                ? System.Windows.Media.Color.FromArgb(0xA8, accent.R, accent.G, accent.B)
                : System.Windows.Media.Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF);
        var headerLine = isLight
            ? System.Windows.Media.Color.FromArgb(0x1C, 0x00, 0x00, 0x00)
            : isLegacy
                ? border
                : System.Windows.Media.Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF);
        var closeGlyph = isLight
            ? System.Windows.Media.Color.FromRgb(0xD9, 0x38, 0x2E)
            : System.Windows.Media.Color.FromRgb(0xFF, 0x69, 0x61);

        return new ThemeChromePalette(bg, head, border, accent, text, muted, overlayBorder, headerLine, closeGlyph, isLight, isLegacy);
    }

    public void ApplyThemeChrome(string? theme, string? customBgColor)
    {
        var p = ResolveThemeChrome(theme, customBgColor);
        _activeBorderColor = p.OverlayBorder;

        OverlayBorder.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(p.IsLight ? (byte)0xEC : (byte)0xE6, p.Bg.R, p.Bg.G, p.Bg.B));
        OverlayHeader.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(p.Head.R, p.Head.G, p.Head.B));
        OverlayHeader.CornerRadius = new CornerRadius(15, 15, 0, 0);
        OverlayHeader.BorderBrush = new SolidColorBrush(p.HeaderLine);

        OverlayTitle.Foreground = p.IsLight
            ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xFF, p.Text.R, p.Text.G, p.Text.B))
            : p.IsLegacy
                ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xFF, p.Accent.R, p.Accent.G, p.Accent.B))
                : new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xFF, p.Text.R, p.Text.G, p.Text.B));
        ClickThroughBtn.Foreground = new SolidColorBrush(p.Accent);
        OpacityDownBtn.Foreground = new SolidColorBrush(p.Muted);
        OpacityUpBtn.Foreground = new SolidColorBrush(p.Muted);
        CloseBtn.Foreground = new SolidColorBrush(p.CloseGlyph);
        ClickThroughFrame.Stroke = new SolidColorBrush(p.Accent);

        Resources["OverlayBtnHover"] = new SolidColorBrush(p.IsLight
            ? System.Windows.Media.Color.FromArgb(0x16, 0x00, 0x00, 0x00)
            : System.Windows.Media.Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
        Resources["OverlayBtnPressed"] = new SolidColorBrush(p.IsLight
            ? System.Windows.Media.Color.FromArgb(0x26, 0x00, 0x00, 0x00)
            : System.Windows.Media.Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));

        try
        {
            OverlayWebView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, p.Bg.R, p.Bg.G, p.Bg.B);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"OverlayWebView DefaultBackgroundColor failed: {ex.Message}");
        }

        if (!_clickThrough)
            OverlayBorder.BorderBrush = new SolidColorBrush(_activeBorderColor);
    }

    internal static bool TryParseHexColor(string? raw, out System.Windows.Media.Color color)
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
            OverlayWebView.CoreWebView2.NavigationStarting += (_, e) =>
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
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); }
                    catch (Exception ex) { Debug.WriteLine($"Overlay external nav open failed: {ex.Message}"); }
                }
            };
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

    private void ApplyNoActivateStyle()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            var ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_LAYERED);
        }
        catch { }
    }

    public void BringToTopNoActivate()
    {
        try
        {
            Topmost = false;
            Topmost = true;
            var hwnd = new WindowInteropHelper(this).EnsureHandle();
            if (hwnd != IntPtr.Zero)
            {
                ApplyNoActivateStyle();
                SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"OverlayWindow.BringToTopNoActivate failed: {ex.Message}");
        }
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
        var baseFlags = ex | WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
        if (enable)
            SetWindowLong(hwnd, GWL_EXSTYLE, baseFlags | WS_EX_TRANSPARENT);
        else
            SetWindowLong(hwnd, GWL_EXSTYLE, baseFlags & ~WS_EX_TRANSPARENT);

        var hk = _settings.Current.Hotkeys.Normalized();
        var ovKey = hk.Overlay;
        var ctKey = hk.ClickThrough;

        OverlayTitle.Text = enable
            ? $"Прокликивание ({ctKey} — вернуть клики)"
            : $"Мини-карта · {ovKey} скрыть · {ctKey} клик";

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
            OverlayBorder.BorderBrush = new SolidColorBrush(_activeBorderColor);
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
        Opacity = Math.Max(0.45, Opacity - 0.1);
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
        HiddenByUser?.Invoke();
    }
}
