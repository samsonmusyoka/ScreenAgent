using System.Globalization;

namespace ScreenAgent.Core.Services;

/// <summary>Parses human key chords ("CTRL+SHIFT+T", "WIN+R", "ENTER") into virtual-key codes.</summary>
public static class KeyChord
{
    public const ushort VK_LBUTTON = 0x01;
    public const ushort VK_BACK = 0x08;
    public const ushort VK_TAB = 0x09;
    public const ushort VK_RETURN = 0x0D;
    public const ushort VK_SHIFT = 0x10;
    public const ushort VK_CONTROL = 0x11;
    public const ushort VK_MENU = 0x12;
    public const ushort VK_CAPITAL = 0x14;
    public const ushort VK_ESCAPE = 0x1B;
    public const ushort VK_SPACE = 0x20;
    public const ushort VK_PRIOR = 0x21;
    public const ushort VK_NEXT = 0x22;
    public const ushort VK_END = 0x23;
    public const ushort VK_HOME = 0x24;
    public const ushort VK_LEFT = 0x25;
    public const ushort VK_UP = 0x26;
    public const ushort VK_RIGHT = 0x27;
    public const ushort VK_DOWN = 0x28;
    public const ushort VK_SNAPSHOT = 0x2C;
    public const ushort VK_INSERT = 0x2D;
    public const ushort VK_DELETE = 0x2E;
    public const ushort VK_LWIN = 0x5B;
    public const ushort VK_NUMPAD0 = 0x60;
    public const ushort VK_MULTIPLY = 0x6A;
    public const ushort VK_ADD = 0x6B;
    public const ushort VK_SUBTRACT = 0x6D;
    public const ushort VK_DECIMAL = 0x6E;
    public const ushort VK_DIVIDE = 0x6F;
    public const ushort VK_F1 = 0x70;
    public const ushort VK_NUMLOCK = 0x90;
    public const ushort VK_SCROLL = 0x91;
    public const ushort VK_LSHIFT = 0xA0;
    public const ushort VK_LCONTROL = 0xA2;
    public const ushort VK_LMENU = 0xA4;
    public const ushort VK_MEDIA_NEXT_TRACK = 0xB0;
    public const ushort VK_MEDIA_PREV_TRACK = 0xB1;
    public const ushort VK_MEDIA_STOP = 0xB2;
    public const ushort VK_MEDIA_PLAY_PAUSE = 0xB3;
    public const ushort VK_VOLUME_MUTE = 0xAD;
    public const ushort VK_VOLUME_DOWN = 0xAE;
    public const ushort VK_VOLUME_UP = 0xAF;
    public const ushort VK_BROWSER_BACK = 0xA6;
    public const ushort VK_BROWSER_FORWARD = 0xA7;
    public const ushort VK_BROWSER_REFRESH = 0xA8;

    private static readonly Dictionary<string, ushort> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CTRL"] = VK_LCONTROL, ["CONTROL"] = VK_LCONTROL, ["LCTRL"] = VK_LCONTROL,
        ["ALT"] = VK_LMENU, ["LMENU"] = VK_LMENU,
        ["SHIFT"] = VK_LSHIFT, ["LSHIFT"] = VK_LSHIFT,
        ["WIN"] = VK_LWIN, ["WINDOWS"] = VK_LWIN, ["META"] = VK_LWIN, ["CMD"] = VK_LWIN, ["SUPER"] = VK_LWIN,
        ["ENTER"] = VK_RETURN, ["RETURN"] = VK_RETURN, ["TAB"] = VK_TAB, ["ESC"] = VK_ESCAPE, ["ESCAPE"] = VK_ESCAPE,
        ["SPACE"] = VK_SPACE, ["BACKSPACE"] = VK_BACK, ["BKSP"] = VK_BACK, ["DELETE"] = VK_DELETE, ["DEL"] = VK_DELETE,
        ["INSERT"] = VK_INSERT, ["INS"] = VK_INSERT, ["HOME"] = VK_HOME, ["END"] = VK_END,
        ["PAGEUP"] = VK_PRIOR, ["PGUP"] = VK_PRIOR, ["PAGEDOWN"] = VK_NEXT, ["PGDN"] = VK_NEXT,
        ["UP"] = VK_UP, ["DOWN"] = VK_DOWN, ["LEFT"] = VK_LEFT, ["RIGHT"] = VK_RIGHT,
        ["CAPSLOCK"] = VK_CAPITAL, ["CAPS"] = VK_CAPITAL, ["NUMLOCK"] = VK_NUMLOCK, ["SCROLLLOCK"] = VK_SCROLL,
        ["PRINTSCREEN"] = VK_SNAPSHOT, ["PRTSC"] = VK_SNAPSHOT, ["SNAPSHOT"] = VK_SNAPSHOT,
        ["PLAY"] = VK_MEDIA_PLAY_PAUSE, ["PAUSE"] = VK_MEDIA_PLAY_PAUSE, ["PLAYPAUSE"] = VK_MEDIA_PLAY_PAUSE,
        ["MEDIAPLAYPAUSE"] = VK_MEDIA_PLAY_PAUSE, ["MEDIANEXT"] = VK_MEDIA_NEXT_TRACK, ["MEDIAPREV"] = VK_MEDIA_PREV_TRACK,
        ["MEDIASTOP"] = VK_MEDIA_STOP, ["VOLUMEUP"] = VK_VOLUME_UP, ["VOLUMEDOWN"] = VK_VOLUME_DOWN, ["VOLUMEMUTE"] = VK_VOLUME_MUTE,
        ["MUTE"] = VK_VOLUME_MUTE, ["BROWSERBACK"] = VK_BROWSER_BACK, ["BROWSERFORWARD"] = VK_BROWSER_FORWARD, ["BROWSERREFRESH"] = VK_BROWSER_REFRESH,
        ["PLUS"] = VK_ADD, ["MINUS"] = VK_SUBTRACT, ["COMMA"] = 0xBC, ["PERIOD"] = 0xBE, ["DOT"] = 0xBE,
        ["SLASH"] = 0xBF, ["BACKSLASH"] = 0xDC, ["SEMICOLON"] = 0xBA, ["QUOTE"] = 0xDE,
        ["LBRACKET"] = 0xDB, ["RBRACKET"] = 0xDD, ["BACKTICK"] = 0xC0
    };

    public static bool IsModifier(ushort vk) => vk is VK_LCONTROL or VK_LMENU or VK_LSHIFT or VK_LWIN or VK_CONTROL or VK_MENU or VK_SHIFT;

    public static bool IsExtendedKey(ushort vk) =>
        vk is VK_PRIOR or VK_NEXT or VK_END or VK_HOME or VK_LEFT or VK_UP or VK_RIGHT or VK_DOWN or VK_INSERT or VK_DELETE
            or VK_SNAPSHOT or VK_NUMLOCK or VK_DIVIDE or VK_LWIN
            or VK_MEDIA_NEXT_TRACK or VK_MEDIA_PREV_TRACK or VK_MEDIA_STOP or VK_MEDIA_PLAY_PAUSE
            or VK_VOLUME_MUTE or VK_VOLUME_DOWN or VK_VOLUME_UP
            or VK_BROWSER_BACK or VK_BROWSER_FORWARD or VK_BROWSER_REFRESH;

    public static ushort ResolveToken(string token)
    {
        token = token.Trim();
        if (token.Length == 0) throw new FormatException("Empty key token.");

        if (Names.TryGetValue(token, out var named)) return named;

        // F1..F24
        if ((token[0] == 'F' || token[0] == 'f') && int.TryParse(token.AsSpan(1), out var fn) && fn is >= 1 and <= 24)
            return (ushort)(VK_F1 + fn - 1);

        // Digits 0..9
        if (token.Length == 1 && token[0] is >= '0' and <= '9') return (ushort)token[0];

        // Letters A..Z
        if (token.Length == 1 && char.IsLetter(token[0])) return (ushort)char.ToUpperInvariant(token[0]);

        // Symbols via VkKeyScan
        if (token.Length == 1)
        {
            var scan = NativeMethods.VkKeyScan(token[0]);
            if (scan != -1) return (ushort)(scan & 0xFF);
        }

        if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            ushort.TryParse(token.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
            return hex;

        throw new FormatException($"Unknown key '{token}'.");
    }

    /// <summary>Parses "CTRL+SHIFT+T" into virtual keys in press order.</summary>
    public static List<ushort> Parse(string? chord)
    {
        if (string.IsNullOrWhiteSpace(chord)) return new List<ushort>();
        var tokens = chord.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var keys = new List<ushort>(tokens.Length);
        foreach (var token in tokens) keys.Add(ResolveToken(token));
        return keys;
    }

    /// <summary>Parses a chord for RegisterHotKey (one non-modifier key plus modifiers).</summary>
    public static bool TryParseHotkey(string? text, out uint modifiers, out uint virtualKey)
    {
        modifiers = 0;
        virtualKey = 0;
        try
        {
            var keys = Parse(text);
            if (keys.Count == 0) return false;
            foreach (var vk in keys)
            {
                switch (vk)
                {
                    case VK_LCONTROL: case VK_CONTROL: modifiers |= NativeMethods.MOD_CONTROL; break;
                    case VK_LMENU: case VK_MENU: modifiers |= NativeMethods.MOD_ALT; break;
                    case VK_LSHIFT: case VK_SHIFT: modifiers |= NativeMethods.MOD_SHIFT; break;
                    case VK_LWIN: modifiers |= NativeMethods.MOD_WIN; break;
                    default:
                        if (virtualKey != 0) return false;
                        virtualKey = vk;
                        break;
                }
            }
            return virtualKey != 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
