using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using ScreenAgent.Core.Services;

namespace ScreenAgent.App.Services;

/// <summary>
/// Registers global hotkeys on the main window's HWND. The kill switch chord is fixed (Ctrl+Alt+Q) and always
/// registered first; voice and read-aloud chords come from settings and are reloaded after the user saves them.
/// A chord already owned by another process is skipped and logged, never silently swapped.
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;
    private const uint KillSwitchId = 0x5A01;
    private const uint VoiceId = 0x5A02;
    private const uint ReadAloudId = 0x5A03;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly IntPtr _hwnd;
    private readonly HwndSource _source;
    private readonly LogService _log;
    private readonly HashSet<uint> _registered = new();
    private bool _disposed;

    public event Action? KillPressed;
    public event Action? VoicePressed;
    public event Action? ReadAloudPressed;

    public GlobalHotkeyService(Window window, LogService log)
    {
        _log = log;
        var helper = new WindowInteropHelper(window);
        _hwnd = helper.EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd) ?? throw new InvalidOperationException("Main window has no HWND source.");
        _source.AddHook(WndProc);
        Register(KillSwitchId, "KILL", "Ctrl+Alt+Q", required: true);
    }

    /// <summary>Re-registers the configurable voice and read-aloud hotkeys. Safe to call repeatedly.</summary>
    public void RegisterConfiguredHotkeys(string? voiceHotkey, string? readAloudHotkey)
    {
        if (_disposed) return;
        Unregister(VoiceId);
        Unregister(ReadAloudId);
        Register(VoiceId, "voice", voiceHotkey, required: false);
        Register(ReadAloudId, "read-aloud", readAloudHotkey, required: false);
    }

    private void Register(uint id, string label, string? chord, bool required)
    {
        if (string.IsNullOrWhiteSpace(chord))
        {
            if (required) _log.Error($"Hotkey {label} is empty; it was not registered.", "hotkey");
            return;
        }

        if (!KeyChord.TryParseHotkey(chord, out var modifiers, out var vk))
        {
            _log.Warn($"Hotkey {label} '{chord}' is not a valid chord (need modifiers plus one key); skipped.", "hotkey");
            return;
        }

        if (RegisterHotKey(_hwnd, (int)id, modifiers | ModNoRepeat, vk))
        {
            _registered.Add(id);
            _log.Info($"Hotkey {label} registered: {chord}.", "hotkey");
        }
        else
        {
            var error = Marshal.GetLastWin32Error();
            _log.Warn($"Hotkey {label} '{chord}' could not be registered (Win32 error {error}); it may be in use by another app.", "hotkey");
        }
    }

    private void Unregister(uint id)
    {
        if (!_registered.Remove(id)) return;
        UnregisterHotKey(_hwnd, (int)id);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmHotkey) return IntPtr.Zero;
        var id = (uint)wParam.ToInt64();
        switch (id)
        {
            case KillSwitchId:
                handled = true;
                KillPressed?.Invoke();
                break;
            case VoiceId:
                handled = true;
                VoicePressed?.Invoke();
                break;
            case ReadAloudId:
                handled = true;
                ReadAloudPressed?.Invoke();
                break;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var id in _registered.ToArray()) Unregister(id);
        _source.RemoveHook(WndProc);
    }
}
