using System.ComponentModel;
using System.Management;
using System.Runtime.InteropServices;
using System.Windows;
using NAudio.CoreAudioApi;
using ScreenAgent.Core.Models;

namespace ScreenAgent.Core.Services;

/// <summary>Mouse, keyboard, clipboard and system-level input helpers built on SendInput and CoreAudio/WMI.</summary>
public sealed class InputService
{
    private static readonly object InputGate = new();

    // ---------- Pointer ----------

    public void MoveMouse(int x, int y, bool smooth = false)
    {
        if (!smooth)
        {
            if (!NativeMethods.SetCursorPos(x, y)) throw new Win32Exception(Marshal.GetLastWin32Error(), "SetCursorPos failed.");
            return;
        }

        if (!NativeMethods.GetCursorPos(out var current)) { NativeMethods.SetCursorPos(x, y); return; }
        var distance = Math.Sqrt(Math.Pow(x - current.X, 2) + Math.Pow(y - current.Y, 2));
        var steps = Math.Clamp((int)(distance / 24), 5, 30);
        for (var i = 1; i <= steps; i++)
        {
            var t = i / (double)steps;
            var px = (int)Math.Round(current.X + (x - current.X) * t);
            var py = (int)Math.Round(current.Y + (y - current.Y) * t);
            NativeMethods.SetCursorPos(px, py);
            Thread.Sleep(6);
        }
    }

    public void Hover(int x, int y) => MoveMouse(x, y);

    public void Click(int x, int y, string button = "left", int count = 1)
    {
        MoveMouse(x, y);
        Thread.Sleep(40);
        count = Math.Clamp(count, 1, 5);
        var flags = button.Trim().ToLowerInvariant() switch
        {
            "right" => (NativeMethods.MOUSEEVENTF_RIGHTDOWN, NativeMethods.MOUSEEVENTF_RIGHTUP),
            "middle" => (NativeMethods.MOUSEEVENTF_MIDDLEDOWN, NativeMethods.MOUSEEVENTF_MIDDLEUP),
            _ => (NativeMethods.MOUSEEVENTF_LEFTDOWN, NativeMethods.MOUSEEVENTF_LEFTUP)
        };

        for (var i = 0; i < count; i++)
        {
            SendMouse(0, 0, 0, flags.Item1);
            Thread.Sleep(25);
            SendMouse(0, 0, 0, flags.Item2);
            if (i < count - 1) Thread.Sleep(70);
        }
    }

    public void DoubleClick(int x, int y, string button = "left") => Click(x, y, button, 2);

    public void Drag(int fromX, int fromY, int toX, int toY, int durationMs = 500, string button = "left")
    {
        var (down, up) = button.Trim().ToLowerInvariant() switch
        {
            "right" => (NativeMethods.MOUSEEVENTF_RIGHTDOWN, NativeMethods.MOUSEEVENTF_RIGHTUP),
            "middle" => (NativeMethods.MOUSEEVENTF_MIDDLEDOWN, NativeMethods.MOUSEEVENTF_MIDDLEUP),
            _ => (NativeMethods.MOUSEEVENTF_LEFTDOWN, NativeMethods.MOUSEEVENTF_LEFTUP)
        };
        MoveMouse(fromX, fromY);
        Thread.Sleep(60);
        SendMouse(0, 0, 0, down);
        var duration = Math.Clamp(durationMs, 100, 15000);
        var steps = Math.Clamp(duration / 15, 6, 80);
        for (var i = 1; i <= steps; i++)
        {
            var t = i / (double)steps;
            NativeMethods.SetCursorPos((int)Math.Round(fromX + (toX - fromX) * t), (int)Math.Round(fromY + (toY - fromY) * t));
            Thread.Sleep(duration / steps);
        }
        SendMouse(0, 0, 0, up);
    }

    public void Scroll(string direction, int amount, int? x = null, int? y = null)
    {
        if (x.HasValue && y.HasValue) MoveMouse(x.Value, y.Value);
        var notches = Math.Clamp((int)Math.Round(Math.Max(1, amount) / 100.0), 1, 100);
        var dir = (direction ?? "down").Trim().ToLowerInvariant();
        switch (dir)
        {
            case "up":
                SendMouse(0, 0, (uint)(120 * notches), NativeMethods.MOUSEEVENTF_WHEEL);
                break;
            case "down":
                SendMouse(0, 0, unchecked((uint)(-120 * notches)), NativeMethods.MOUSEEVENTF_WHEEL);
                break;
            case "right":
                SendMouse(0, 0, (uint)(120 * notches), NativeMethods.MOUSEEVENTF_HWHEEL);
                break;
            case "left":
                SendMouse(0, 0, unchecked((uint)(-120 * notches)), NativeMethods.MOUSEEVENTF_HWHEEL);
                break;
            default:
                throw new ArgumentException($"Unknown scroll direction '{direction}'.");
        }
    }

    private static void SendMouse(int dx, int dy, uint data, uint flags)
    {
        var input = new NativeMethods.INPUT
        {
            type = NativeMethods.INPUT_MOUSE,
            U = new NativeMethods.InputUnion
            {
                mi = new NativeMethods.MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags }
            }
        };
        SendInputs(new[] { input });
    }

    // ---------- Keyboard ----------

    public void PressKey(string chord) => PressKeys(KeyChord.Parse(chord));

    public void PressKey(IEnumerable<string> tokens) => PressKeys(KeyChord.Parse(string.Join("+", tokens)));

    public void PressKeys(IReadOnlyList<ushort> keys)
    {
        if (keys.Count == 0) return;

        var events = new List<NativeMethods.INPUT>(keys.Count * 2);
        foreach (var key in keys) events.Add(KeyInput(key, keyUp: false));
        for (var i = keys.Count - 1; i >= 0; i--) events.Add(KeyInput(keys[i], keyUp: true));
        SendInputs(events.ToArray());
    }

    public void HotkeySequence(IEnumerable<string> sequence)
    {
        foreach (var raw in sequence)
        {
            var item = raw.Trim();
            if (item.Length == 0) continue;
            if (item.StartsWith("wait:", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(item[5..].Trim(), out var ms)) Thread.Sleep(Math.Clamp(ms, 0, 60000));
                continue;
            }

            if (item.StartsWith("type:", StringComparison.OrdinalIgnoreCase))
            {
                TypeText(item[5..]);
                continue;
            }

            PressKey(item);
            Thread.Sleep(60);
        }
    }

    public void TypeText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var count = 0;
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '\r':
                    continue;
                case '\n':
                    PressKeys(new[] { KeyChord.VK_RETURN });
                    break;
                case '\t':
                    PressKeys(new[] { KeyChord.VK_TAB });
                    break;
                default:
                    var down = new NativeMethods.INPUT
                    {
                        type = NativeMethods.INPUT_KEYBOARD,
                        U = new NativeMethods.InputUnion
                        {
                            ki = new NativeMethods.KEYBDINPUT { wVk = 0, wScan = ch, dwFlags = NativeMethods.KEYEVENTF_UNICODE }
                        }
                    };
                    var up = new NativeMethods.INPUT
                    {
                        type = NativeMethods.INPUT_KEYBOARD,
                        U = new NativeMethods.InputUnion
                        {
                            ki = new NativeMethods.KEYBDINPUT { wVk = 0, wScan = ch, dwFlags = NativeMethods.KEYEVENTF_UNICODE | NativeMethods.KEYEVENTF_KEYUP }
                        }
                    };
                    SendInputs(new[] { down, up });
                    break;
            }

            if (++count % 20 == 0) Thread.Sleep(8);
        }
    }

    public void SelectAll() => PressKey("CTRL+A");
    public void ClearField() { PressKey("CTRL+A"); Thread.Sleep(40); PressKey("BACKSPACE"); }
    public void Paste() => PressKey("CTRL+V");
    public void Copy() => PressKey("CTRL+C");
    public void Cut() => PressKey("CTRL+X");

    private static NativeMethods.INPUT KeyInput(ushort vk, bool keyUp)
    {
        uint flags = keyUp ? NativeMethods.KEYEVENTF_KEYUP : 0;
        if (KeyChord.IsExtendedKey(vk)) flags |= NativeMethods.KEYEVENTF_EXTENDEDKEY;
        return new NativeMethods.INPUT
        {
            type = NativeMethods.INPUT_KEYBOARD,
            U = new NativeMethods.InputUnion
            {
                ki = new NativeMethods.KEYBDINPUT { wVk = vk, wScan = (ushort)(NativeMethods.MapVirtualKey(vk, 0) & 0xFF), dwFlags = flags }
            }
        };
    }

    private static void SendInputs(NativeMethods.INPUT[] inputs)
    {
        if (inputs.Length == 0) return;
        lock (InputGate)
        {
            var sent = NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
            if (sent != inputs.Length)
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"SendInput sent {sent}/{inputs.Length} events.");
        }
    }

    // ---------- Clipboard ----------

    public void SetClipboardText(string text) => RunSta(() =>
    {
        if (string.IsNullOrEmpty(text)) Clipboard.Clear();
        else Clipboard.SetText(text);
        return true;
    });

    public string GetClipboardText() => RunSta(() => Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty);

    private static T RunSta<T>(Func<T> func)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { result = func(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(5000)) throw new TimeoutException("Clipboard operation timed out.");
        if (error is not null) throw new InvalidOperationException($"Clipboard operation failed: {error.Message}", error);
        return result;
    }

    // ---------- Audio / media ----------

    public void Media(string action, double seconds = 0)
    {
        switch ((action ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "play":
            case "pause":
            case "toggle":
                PressKeys(new[] { KeyChord.VK_MEDIA_PLAY_PAUSE });
                break;
            case "next":
            case "next_track":
                PressKeys(new[] { KeyChord.VK_MEDIA_NEXT_TRACK });
                break;
            case "previous":
            case "prev":
                PressKeys(new[] { KeyChord.VK_MEDIA_PREV_TRACK });
                break;
            case "stop":
                PressKeys(new[] { KeyChord.VK_MEDIA_STOP });
                break;
            case "seek":
                var key = seconds >= 0 ? KeyChord.VK_RIGHT : KeyChord.VK_LEFT;
                var presses = Math.Clamp((int)Math.Round(Math.Abs(seconds) / 5.0), 1, 30);
                for (var i = 0; i < presses; i++)
                {
                    PressKeys(new[] { key });
                    Thread.Sleep(45);
                }
                break;
            default:
                throw new ArgumentException($"Unknown media action '{action}'.");
        }
    }

    public void SetVolume(string action, int? level = null)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        var volume = device.AudioEndpointVolume;
        switch ((action ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "mute":
                volume.Mute = true;
                break;
            case "unmute":
                volume.Mute = false;
                break;
            case "set":
                if (level is null) throw new ArgumentException("volume set requires a level (0-100).");
                volume.Mute = false;
                volume.MasterVolumeLevelScalar = Math.Clamp(level.Value, 0, 100) / 100f;
                break;
            case "up":
                volume.Mute = false;
                volume.MasterVolumeLevelScalar = Math.Clamp(volume.MasterVolumeLevelScalar + 0.05f, 0f, 1f);
                break;
            case "down":
                volume.MasterVolumeLevelScalar = Math.Clamp(volume.MasterVolumeLevelScalar - 0.05f, 0f, 1f);
                break;
            default:
                throw new ArgumentException($"Unknown volume action '{action}'.");
        }
    }

    public int GetVolumePercent()
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        return (int)Math.Round(device.AudioEndpointVolume.MasterVolumeLevelScalar * 100);
    }

    public void SetBrightness(int level)
    {
        level = Math.Clamp(level, 0, 100);
        using var searcher = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
        var updated = 0;
        foreach (ManagementObject method in searcher.Get())
        {
            var result = method.InvokeMethod("WmiSetBrightness", new object[] { 0u, (byte)level });
            method.Dispose();
            if (result is null) updated++;
        }

        if (updated == 0)
            throw new InvalidOperationException("No WMI-controllable display was found (external monitors often do not expose WmiMonitorBrightnessMethods).");
    }
}
