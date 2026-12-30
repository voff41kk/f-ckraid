using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace RaidCommand.Services;

public sealed record HotkeyBindingStatus(string Action, string Label, string Key, bool Ok, int ErrorCode, string Message);

public sealed class HotkeyService : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const int WM_INPUT = 0x00FF;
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

    private const ushort HID_USAGE_PAGE_GENERIC = 0x01;
    private const ushort HID_USAGE_GENERIC_KEYBOARD = 0x06;
    private const uint RIDEV_INPUTSINK = 0x00000100;
    private const uint RIDEV_REMOVE = 0x00000001;
    private const uint RID_INPUT = 0x10000003;
    private const uint RIM_TYPEKEYBOARD = 1;
    private const ushort RI_KEY_BREAK = 0x0001;

    private const int VK_SHIFT = 0x10;
    private const int VK_CONTROL = 0x11;
    private const int VK_MENU = 0x12;
    private const int VK_LSHIFT = 0xA0;
    private const int VK_RSHIFT = 0xA1;
    private const int VK_LCONTROL = 0xA2;
    private const int VK_RCONTROL = 0xA3;
    private const int VK_LMENU = 0xA4;
    private const int VK_RMENU = 0xA5;
    private const long DebounceMs = 220;

    [StructLayout(LayoutKind.Sequential)]
    internal struct RAWINPUTDEVICE
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public IntPtr Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RAWINPUTHEADER
    {
        public uint Type;
        public uint Size;
        public IntPtr Device;
        public IntPtr WParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RAWKEYBOARD
    {
        public ushort MakeCode;
        public ushort Flags;
        public ushort Reserved;
        public ushort VKey;
        public uint Message;
        public uint ExtraInformation;
    }

    private sealed record ActiveBinding(int Id, uint Vk, uint Mods);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

    private HwndSource? _source;
    private IntPtr _hwnd;
    private bool _rawInputRegistered;
    private readonly List<ActiveBinding> _bindings = new();
    private readonly HashSet<int> _pressedVks = new();
    private readonly Dictionary<int, long> _lastFiredTick = new();
    private readonly object _bindLock = new();

    public IReadOnlyList<HotkeyBindingStatus> LastStatuses { get; private set; } = Array.Empty<HotkeyBindingStatus>();
    public bool IsRawInputActive => _rawInputRegistered;

    public event Action? OcrItemPressed;
    public event Action? ToggleOverlayPressed;
    public event Action? ToggleClickThroughPressed;
    public event Action? CenterPlayerPressed;
    public event Action? ScreenSyncPressed;

    public static bool IsRunningAsAdmin()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsEftConfiguredAsAdmin()
    {
        return HasRunAsAdminLayer(Registry.CurrentUser) || HasRunAsAdminLayer(Registry.LocalMachine);
    }

    private static bool HasRunAsAdminLayer(RegistryKey root)
    {
        try
        {
            using var key = root.OpenSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers", writable: false);
            if (key == null) return false;
            foreach (var name in key.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                bool isEft = name.EndsWith(@"\BsgLauncher.exe", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(@"\EscapeFromTarkov.exe", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(@"\EscapeFromTarkov_BE.exe", StringComparison.OrdinalIgnoreCase);
                if (!isEft) continue;
                var val = key.GetValue(name)?.ToString() ?? "";
                if (val.Contains("RUNASADMIN", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch { }
        return false;
    }

    public List<string> Attach(Window window, HotkeyConfig? config = null)
    {
        var helper = new WindowInteropHelper(window);
        _hwnd = helper.EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
        RegisterRawKeyboard();
        return Rebind(config ?? new HotkeyConfig());
    }

    private void RegisterRawKeyboard()
    {
        if (_hwnd == IntPtr.Zero) return;
        try
        {
            var rid = new[]
            {
                new RAWINPUTDEVICE
                {
                    UsagePage = HID_USAGE_PAGE_GENERIC,
                    Usage = HID_USAGE_GENERIC_KEYBOARD,
                    Flags = RIDEV_INPUTSINK,
                    Target = _hwnd
                }
            };
            _rawInputRegistered = RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
        }
        catch
        {
            _rawInputRegistered = false;
        }
    }

    private void UnregisterRawKeyboard()
    {
        if (!_rawInputRegistered) return;
        try
        {
            var rid = new[]
            {
                new RAWINPUTDEVICE
                {
                    UsagePage = HID_USAGE_PAGE_GENERIC,
                    Usage = HID_USAGE_GENERIC_KEYBOARD,
                    Flags = RIDEV_REMOVE,
                    Target = IntPtr.Zero
                }
            };
            RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
        }
        catch { }
        _rawInputRegistered = false;
    }

    public List<string> Rebind(HotkeyConfig config)
    {
        var warnings = new List<string>();
        var statuses = new List<HotkeyBindingStatus>(5);
        lock (_bindLock)
        {
            _bindings.Clear();
            _pressedVks.Clear();
        }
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

            lock (_bindLock)
            {
                _bindings.Add(new ActiveBinding(id, vk, mods));
            }

            if (!RegisterHotKey(_hwnd, id, mods | MOD_NOREPEAT, vk))
            {
                var err = Marshal.GetLastWin32Error();
                if (err == ERROR_HOTKEY_ALREADY_REGISTERED && _rawInputRegistered)
                {
                    statuses.Add(new HotkeyBindingStatus(action, label, displayKey, true, 0, "Работает через Raw Input"));
                }
                else
                {
                    var msg = err == ERROR_HOTKEY_ALREADY_REGISTERED
                        ? $"Клавиша {displayKey} занята другой программой"
                        : $"Не удалось назначить клавишу {displayKey} (код {err})";
                    System.Diagnostics.Debug.WriteLine($"Hotkey busy ({err}): {label} -> {displayKey}");
                    warnings.Add($"{msg} ({label})");
                    statuses.Add(new HotkeyBindingStatus(action, label, displayKey, false, err, msg));
                }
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

    internal int? ProcessRawKeyEvent(int vKey, bool isKeyUp, long nowTick)
    {
        if (vKey is <= 0 or >= 0xFF) return null;
        if (isKeyUp)
        {
            lock (_bindLock) _pressedVks.Remove(vKey);
            return null;
        }

        int? matchedId = null;
        lock (_bindLock)
        {
            // Ignore auto-repeat while key is held down
            if (!_pressedVks.Add(vKey)) return null;

            bool ctrl = _pressedVks.Contains(VK_CONTROL) || _pressedVks.Contains(VK_LCONTROL) || _pressedVks.Contains(VK_RCONTROL);
            bool alt = _pressedVks.Contains(VK_MENU) || _pressedVks.Contains(VK_LMENU) || _pressedVks.Contains(VK_RMENU);
            bool shift = _pressedVks.Contains(VK_SHIFT) || _pressedVks.Contains(VK_LSHIFT) || _pressedVks.Contains(VK_RSHIFT);

            foreach (var b in _bindings)
            {
                if (b.Vk != (uint)vKey) continue;
                // When no modifiers are bound (e.g. plain F6–F10), trigger even if player is holding Shift/Ctrl/Alt in-game
                if (b.Mods == MOD_NONE)
                {
                    matchedId = b.Id;
                    break;
                }
                bool needCtrl = (b.Mods & MOD_CONTROL) != 0;
                bool needAlt = (b.Mods & MOD_ALT) != 0;
                bool needShift = (b.Mods & MOD_SHIFT) != 0;
                if (ctrl == needCtrl && alt == needAlt && shift == needShift)
                {
                    matchedId = b.Id;
                    break;
                }
            }
        }

        if (matchedId.HasValue && ShouldFireDebounced(matchedId.Value, nowTick))
            return matchedId.Value;
        return null;
    }

    private bool ShouldFireDebounced(int id, long nowTick)
    {
        lock (_bindLock)
        {
            if (_lastFiredTick.TryGetValue(id, out var prev) && (nowTick - prev) < DebounceMs)
                return false;
            _lastFiredTick[id] = nowTick;
            return true;
        }
    }

    private void FireActionDebounced(int id)
    {
        if (!ShouldFireDebounced(id, Environment.TickCount64)) return;
        FireAction(id);
    }

    private void FireAction(int id)
    {
        switch (id)
        {
            case ID_OCR_ITEM: OcrItemPressed?.Invoke(); break;
            case ID_TOGGLE_OVERLAY: ToggleOverlayPressed?.Invoke(); break;
            case ID_TOGGLE_CLICKTHROUGH: ToggleClickThroughPressed?.Invoke(); break;
            case ID_CENTER_PLAYER: CenterPlayerPressed?.Invoke(); break;
            case ID_SCREEN_SYNC: ScreenSyncPressed?.Invoke(); break;
        }
    }

    private void HandleRawInput(IntPtr lParam)
    {
        uint size = 0;
        uint headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
        GetRawInputData(lParam, RID_INPUT, IntPtr.Zero, ref size, headerSize);
        if (size < headerSize || size > 4096) return;

        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetRawInputData(lParam, RID_INPUT, buf, ref size, headerSize) != size)
                return;
            var header = Marshal.PtrToStructure<RAWINPUTHEADER>(buf);
            if (header.Type != RIM_TYPEKEYBOARD) return;
            var kb = Marshal.PtrToStructure<RAWKEYBOARD>(IntPtr.Add(buf, (int)headerSize));
            bool isKeyUp = (kb.Flags & RI_KEY_BREAK) != 0;
            var firedId = ProcessRawKeyEvent(kb.VKey, isKeyUp, Environment.TickCount64);
            if (firedId.HasValue)
                FireAction(firedId.Value);
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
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
            var id = wParam.ToInt32();
            if (id is >= ID_OCR_ITEM and <= ID_SCREEN_SYNC)
            {
                FireActionDebounced(id);
                handled = true;
            }
        }
        else if (msg == WM_INPUT)
        {
            HandleRawInput(lParam);
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        UnregisterRawKeyboard();
        if (_hwnd != IntPtr.Zero)
        {
            UnregisterAll();
            _hwnd = IntPtr.Zero;
        }
        _source?.RemoveHook(WndProc);
        _source = null;
    }
}
