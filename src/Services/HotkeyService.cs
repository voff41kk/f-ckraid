using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace RaidCommand.Services;

public sealed record HotkeyBindingStatus(string Action, string Label, string Key, bool Ok, int ErrorCode, string Message);

public sealed class HotkeyService : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    public const int ID_OCR_ITEM = 9000;
    public const int ID_TOGGLE_OVERLAY = 9001;
    public const int ID_TOGGLE_CLICKTHROUGH = 9002;
    public const int ID_CENTER_PLAYER = 9003;
    public const int ID_SCREEN_SYNC = 9004;

    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint MOD_NONE = 0x0000;
    private const int ERROR_HOTKEY_ALREADY_REGISTERED = 1409;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private HwndSource? _source;
    private IntPtr _hwnd;

    public IReadOnlyList<HotkeyBindingStatus> LastStatuses { get; private set; } = Array.Empty<HotkeyBindingStatus>();

    public event Action? OcrItemPressed;
    public event Action? ToggleOverlayPressed;
    public event Action? ToggleClickThroughPressed;
    public event Action? CenterPlayerPressed;
    public event Action? ScreenSyncPressed;

    public List<string> Attach(Window window, HotkeyConfig? config = null)
    {
        var helper = new WindowInteropHelper(window);
        _hwnd = helper.EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
        return Rebind(config ?? new HotkeyConfig());
    }

    public List<string> Rebind(HotkeyConfig config)
    {
        var warnings = new List<string>();
        var statuses = new List<HotkeyBindingStatus>(5);
        if (_hwnd == IntPtr.Zero)
        {
            LastStatuses = statuses;
            return warnings;
        }

        UnregisterAll();
        var cfg = (config ?? new HotkeyConfig()).Normalized();

        TryBind(ID_SCREEN_SYNC, cfg.ScreenSync, "F6", "screenSync", "OCR-скан меню", warnings, statuses);
        TryBind(ID_OCR_ITEM, cfg.Ocr, "F7", "ocr", "OCR", warnings, statuses);
        TryBind(ID_TOGGLE_OVERLAY, cfg.Overlay, "F8", "overlay", "Оверлей", warnings, statuses);
        TryBind(ID_TOGGLE_CLICKTHROUGH, cfg.ClickThrough, "F9", "clickThrough", "Прокликивание", warnings, statuses);
        TryBind(ID_CENTER_PLAYER, cfg.Center, "F10", "center", "Центр игрока", warnings, statuses);

        LastStatuses = statuses;
        return warnings;
    }

    private void TryBind(
        int id,
        string raw,
        string fallback,
        string action,
        string label,
        List<string> warnings,
        List<HotkeyBindingStatus> statuses)
    {
        var displayKey = raw;
        var invalidMsg = "";
        try
        {
            if (!TryParseHotkey(raw, out var mods, out var vk))
            {
                invalidMsg = $"Некорректная клавиша для «{label}»: {raw} (использую {fallback})";
                warnings.Add(invalidMsg);
                displayKey = fallback;
                TryParseHotkey(fallback, out mods, out vk);
            }

            if (!RegisterHotKey(_hwnd, id, mods | MOD_NOREPEAT, vk))
            {
                var err = Marshal.GetLastWin32Error();
                var msg = err == ERROR_HOTKEY_ALREADY_REGISTERED
                    ? $"Клавиша {displayKey} занята другой программой"
                    : $"Не удалось назначить клавишу {displayKey} (код {err})";
                System.Diagnostics.Debug.WriteLine($"Hotkey busy ({err}): {label} -> {displayKey}");
                warnings.Add($"{msg} ({label})");
                statuses.Add(new HotkeyBindingStatus(action, label, displayKey, false, err, msg));
            }
            else
            {
                statuses.Add(new HotkeyBindingStatus(action, label, displayKey, true, 0, invalidMsg));
            }
        }
        catch (Exception ex)
        {
            var msg = $"Ошибка привязки {label}: {ex.Message}";
            System.Diagnostics.Debug.WriteLine($"Hotkey register failed ({label}): {ex.Message}");
            warnings.Add(msg);
            statuses.Add(new HotkeyBindingStatus(action, label, displayKey, false, ex.HResult, msg));
        }
    }

    public static bool TryParseHotkey(string? raw, out uint modifiers, out uint vk)
    {
        modifiers = MOD_NONE;
        vk = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var parts = raw.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;

        var keyToken = parts[^1].ToUpperInvariant();
        for (int i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToUpperInvariant())
            {
                case "CTRL":
                case "CONTROL":
                    modifiers |= MOD_CONTROL;
                    break;
                case "ALT":
                    modifiers |= MOD_ALT;
                    break;
                case "SHIFT":
                    modifiers |= MOD_SHIFT;
                    break;
                default:
                    return false;
            }
        }

        if (keyToken.StartsWith('F') && int.TryParse(keyToken[1..], out var fn) && fn >= 1 && fn <= 12)
        {
            vk = (uint)(0x70 + (fn - 1));
            return true;
        }

        if (keyToken.Length == 1)
        {
            var c = keyToken[0];
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                vk = c;
                return true;
            }
        }

        switch (keyToken)
        {
            case "INSERT": case "INS": vk = 0x2D; return true;
            case "DELETE": case "DEL": vk = 0x2E; return true;
            case "HOME": vk = 0x24; return true;
            case "END": vk = 0x23; return true;
            case "PAGEUP": case "PGUP": vk = 0x21; return true;
            case "PAGEDOWN": case "PGDN": vk = 0x22; return true;
        }

        return false;
    }

    private void UnregisterAll()
    {
        if (_hwnd == IntPtr.Zero) return;
        try { UnregisterHotKey(_hwnd, ID_OCR_ITEM); } catch { }
        try { UnregisterHotKey(_hwnd, ID_TOGGLE_OVERLAY); } catch { }
        try { UnregisterHotKey(_hwnd, ID_TOGGLE_CLICKTHROUGH); } catch { }
        try { UnregisterHotKey(_hwnd, ID_CENTER_PLAYER); } catch { }
        try { UnregisterHotKey(_hwnd, ID_SCREEN_SYNC); } catch { }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            switch (wParam.ToInt32())
            {
                case ID_OCR_ITEM:
                    OcrItemPressed?.Invoke();
                    handled = true;
                    break;
                case ID_TOGGLE_OVERLAY:
                    ToggleOverlayPressed?.Invoke();
                    handled = true;
                    break;
                case ID_TOGGLE_CLICKTHROUGH:
                    ToggleClickThroughPressed?.Invoke();
                    handled = true;
                    break;
                case ID_CENTER_PLAYER:
                    CenterPlayerPressed?.Invoke();
                    handled = true;
                    break;
                case ID_SCREEN_SYNC:
                    ScreenSyncPressed?.Invoke();
                    handled = true;
                    break;
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_hwnd != IntPtr.Zero)
        {
            UnregisterAll();
            _hwnd = IntPtr.Zero;
        }
        _source?.RemoveHook(WndProc);
        _source = null;
    }
}
