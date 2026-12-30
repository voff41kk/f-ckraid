using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RaidCommand.Services;

namespace RaidCommand;

public partial class ItemPopupWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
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

    private static readonly HttpClient IconHttp = new() { Timeout = TimeSpan.FromSeconds(4) };
    private static readonly string IconCacheDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "RaidCommand", "cache", "item_icons");

    private readonly DispatcherTimer _timer;
    private int _iconSeq;

    static ItemPopupWindow()
    {
        IconHttp.DefaultRequestHeaders.UserAgent.ParseAdd($"FuckRaid/{SettingsService.AppVersion}");
    }

    public ItemPopupWindow()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6.5) };
        _timer.Tick += (_, _) => { _timer.Stop(); Hide(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Hide(); };
        SourceInitialized += (_, _) => ApplyNoActivateStyle();
    }

    private void ApplyNoActivateStyle()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    }

    public void BringToTopNoActivate()
    {
        try
        {
            Topmost = false;
            Topmost = true;
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }
        catch { }
    }

    public void ShowCard(ItemCardInfo card, System.Drawing.Point cursor)
    {
        ItemName.Text = card.Name;
        var pct = (int)Math.Round(Math.Clamp(card.MatchScore, 0.0, 1.0) * 100);
        ItemSub.Text = $"{card.ShortName} · совпадение {pct}%";
        FleaVal.Text = card.FleaPrice > 0 ? $"{card.FleaPrice:N0} ₽" : "—";
        TrendVal.Text = card.Change48h != 0 ? $"{(card.Change48h > 0 ? "+" : "")}{card.Change48h:F1}% (48ч)" : "";
        TrendVal.Foreground = new SolidColorBrush(card.Change48h >= 0
            ? System.Windows.Media.Color.FromRgb(0x34, 0xC7, 0x59)
            : System.Windows.Media.Color.FromRgb(0xFF, 0x69, 0x61));

        TraderVal.Text = card.TraderPrice > 0 ? $"{card.TraderPrice:N0} ₽" : "—";
        TraderName.Text = card.TraderName;
        SlotVal.Text = card.PricePerSlot > 0 ? $"{card.PricePerSlot:N0} ₽" : "—";
        SizeVal.Text = $"{card.Width}×{card.Height} · {card.Weight:F2} кг";

        if (card.FleaPrice > 0 && card.FleaFee > 0)
        {
            var feePart = $"Барахолка чист.: ~{card.NetFleaPrice:N0} ₽ (ком. ~{card.FleaFee:N0} ₽)";
            BasePriceVal.Text = card.BasePrice > 0
                ? $"{feePart} · База: {card.BasePrice:N0} ₽"
                : feePart;
            BasePriceVal.Visibility = Visibility.Visible;
        }
        else if (card.BasePrice > 0)
        {
            BasePriceVal.Text = $"База / Сектанты: {card.BasePrice:N0} ₽";
            BasePriceVal.Visibility = Visibility.Visible;
        }
        else
        {
            BasePriceVal.Visibility = Visibility.Collapsed;
        }

        if (!string.IsNullOrWhiteSpace(card.AmmoInfo))
        {
            AmmoVal.Text = card.AmmoInfo;
            AmmoRow.Visibility = Visibility.Visible;
        }
        else
        {
            AmmoRow.Visibility = Visibility.Collapsed;
        }

        ItemImg.Source = null;
        var seq = ++_iconSeq;
        if (!string.IsNullOrEmpty(card.Id) && !string.IsNullOrEmpty(card.Icon))
            _ = LoadIconAsync(card.Id, card.Icon, seq);

        BadgesPanel.Children.Clear();
        if (!string.IsNullOrWhiteSpace(card.Verdict))
        {
            var (fg, bg) = card.VerdictTone switch
            {
                "keep" => ("#FF9F0A", "#24FF9F0A"),
                "squad" => ("#59B8E6", "#2659B8E6"),
                "flea" => ("#34C759", "#2434C759"),
                "trader" => ("#5EA0FF", "#245EA0FF"),
                _ => ("#B4BAC8", "#1FFFFFFF")
            };
            AddBadge(card.Verdict, fg, bg);
        }
        if (card.IsKappa) AddBadge("Каппа · Коллекционер", "#FF9F0A", "#24FF9F0A");
        if (card.NeededForQuests.Any(q => q.StartsWith("★"))) AddBadge("Активный квест", "#34C759", "#2434C759");
        if (card.NeededBySquad is { Count: > 0 }) AddBadge("Отряд: нужно другу", "#59B8E6", "#2659B8E6");
        if (card.NeededForHideout.Count > 0) AddBadge("Нужен в убежище", "#5EA0FF", "#245EA0FF");

        NotesPanel.Children.Clear();
        if (card.NeededBySquad is { Count: > 0 })
        {
            foreach (var s in card.NeededBySquad.Take(2))
                NotesPanel.Children.Add(new TextBlock { Text = $"Отряд: {s}", Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x8F, 0xD9, 0xFB)), FontSize = 11, FontFamily = new System.Windows.Media.FontFamily("Segoe UI"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1.5, 0, 1.5) });
        }
        if (!string.IsNullOrWhiteSpace(card.TopBarter))
        {
            NotesPanel.Children.Add(new TextBlock { Text = $"Бартер: {card.TopBarter}", Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF4, 0xC4, 0x65)), FontSize = 11, FontFamily = new System.Windows.Media.FontFamily("Segoe UI"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1.5, 0, 1.5) });
        }
        foreach (var q in card.NeededForQuests.Take(2))
            NotesPanel.Children.Add(new TextBlock { Text = $"Квест: {q}", Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xD6, 0xDA, 0xE5)), FontSize = 11, FontFamily = new System.Windows.Media.FontFamily("Segoe UI"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1.5, 0, 1.5) });
        foreach (var h in card.NeededForHideout.Take(2))
            NotesPanel.Children.Add(new TextBlock { Text = $"Убежище: {h}", Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x94, 0x9B, 0xAE)), FontSize = 11, FontFamily = new System.Windows.Media.FontFamily("Segoe UI"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1.5, 0, 1.5) });

        PositionNearCursor(cursor);
        Show();
        ApplyNoActivateStyle();
        UpdateLayout();
        PositionNearCursor(cursor);
        BringToTopNoActivate();
        _timer.Stop();
        _timer.Start();
    }

    public void ShowNotFound(string rawOcr, System.Drawing.Point cursor)
    {
        ++_iconSeq;
        ItemName.Text = "Предмет не распознан";
        ItemSub.Text = string.IsNullOrWhiteSpace(rawOcr) ? "Наведи курсор на название предмета и нажми F7" : $"OCR: {rawOcr.Replace('\n', ' ').Trim()}";
        FleaVal.Text = "—"; TrendVal.Text = "";
        TraderVal.Text = "—"; TraderName.Text = "";
        SlotVal.Text = "—"; SizeVal.Text = "";
        BasePriceVal.Visibility = Visibility.Collapsed;
        AmmoRow.Visibility = Visibility.Collapsed;
        ItemImg.Source = null;
        BadgesPanel.Children.Clear();
        NotesPanel.Children.Clear();
        PositionNearCursor(cursor);
        Show();
        ApplyNoActivateStyle();
        UpdateLayout();
        PositionNearCursor(cursor);
        BringToTopNoActivate();
        _timer.Stop();
        _timer.Start();
    }

    private async Task LoadIconAsync(string itemId, string iconUrl, int seq)
    {
        try
        {
            Directory.CreateDirectory(IconCacheDir);
            var safeId = new string(itemId.Where(char.IsLetterOrDigit).ToArray());
            if (safeId.Length == 0) return;

            if (!Uri.TryCreate(iconUrl, UriKind.Absolute, out var uri) ||
                !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
                !(uri.Host.Equals("assets.tarkov.dev", StringComparison.OrdinalIgnoreCase) ||
                  uri.Host.EndsWith(".tarkov.dev", StringComparison.OrdinalIgnoreCase)))
                return;

            var ext = Path.GetExtension(uri.AbsolutePath);
            if (string.IsNullOrEmpty(ext) || ext.Length > 5) ext = ".webp";
            var localPath = Path.Combine(IconCacheDir, safeId + ext);

            byte[]? bytes = null;
            if (File.Exists(localPath))
            {
                bytes = await File.ReadAllBytesAsync(localPath);
            }
            else
            {
                using var resp = await IconHttp.GetAsync(uri);
                if (!resp.IsSuccessStatusCode) return;
                bytes = await resp.Content.ReadAsByteArrayAsync();
                if (bytes.Length > 100)
                {
                    var tmp = localPath + ".tmp";
                    await File.WriteAllBytesAsync(tmp, bytes);
                    File.Move(tmp, localPath, overwrite: true);
                }
            }

            if (bytes == null || bytes.Length < 100) return;

            BitmapImage? bi = null;
            try
            {
                using var ms = new MemoryStream(bytes);
                bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.StreamSource = ms;
                bi.EndInit();
                bi.Freeze();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ItemPopup icon decode failed: {ex.Message}");
                return;
            }

            if (!Dispatcher.HasShutdownStarted)
            {
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (seq == _iconSeq) ItemImg.Source = bi;
                });
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ItemPopup icon fetch failed: {ex.Message}");
        }
    }

    private void PositionNearCursor(System.Drawing.Point cursor)
    {
        var screenWa = System.Windows.Forms.Screen.FromPoint(cursor).WorkingArea;

        double scaleX = 1.0, scaleY = 1.0;
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget != null)
        {
            var m = src.CompositionTarget.TransformFromDevice;
            scaleX = m.M11;
            scaleY = m.M22;
        }
        else
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            if (dpi.DpiScaleX > 0) scaleX = 1.0 / dpi.DpiScaleX;
            if (dpi.DpiScaleY > 0) scaleY = 1.0 / dpi.DpiScaleY;
        }

        double curX = cursor.X * scaleX;
        double curY = cursor.Y * scaleY;
        double waLeft = screenWa.Left * scaleX;
        double waTop = screenWa.Top * scaleY;
        double waRight = screenWa.Right * scaleX;
        double waBottom = screenWa.Bottom * scaleY;

        UpdateLayout();
        double cardW = ActualWidth > 0 ? ActualWidth : Width;
        double cardH = ActualHeight > 0 ? ActualHeight : 220;

        double x = curX + 20;
        double y = curY + 18;
        if (x + cardW > waRight - 10) x = curX - cardW - 18;
        if (y + cardH > waBottom - 10) y = waBottom - cardH - 10;

        Left = Math.Clamp(x, waLeft + 8, Math.Max(waLeft + 8, waRight - cardW - 8));
        Top = Math.Clamp(y, waTop + 8, Math.Max(waTop + 8, waBottom - cardH - 8));
    }

    private void AddBadge(string text, string fgHex, string bgHex)
    {
        var fg = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(fgHex);
        var bg = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(bgHex);
        var b = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(bg),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x55, fg.R, fg.G, fg.B)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 2.5, 8, 2.5),
            Margin = new Thickness(0, 0, 5, 4),
            Child = new TextBlock { Text = text, Foreground = new SolidColorBrush(fg), FontSize = 10, FontWeight = FontWeights.SemiBold, FontFamily = new System.Windows.Media.FontFamily("Segoe UI") }
        };
        BadgesPanel.Children.Add(b);
    }

    private void Card_Click(object sender, MouseButtonEventArgs e) { _timer.Stop(); Hide(); }
    private void Close_Click(object sender, RoutedEventArgs e) { e.Handled = true; _timer.Stop(); Hide(); }
}
