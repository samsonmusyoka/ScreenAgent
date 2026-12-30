using System.Diagnostics;
using System.Text;

namespace ScreenAgent.Core.Services;

public sealed class WindowInfo
{
    public long Handle { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Process { get; set; } = string.Empty;
    public int ProcessId { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    public override string ToString() => $"{Process}: \"{Title}\" ({X},{Y} {Width}x{Height})";
}

/// <summary>Enumerates, focuses, launches, closes and arranges top-level windows.</summary>
public sealed class WindowService
{
    private readonly InputService _input;

    public WindowService(InputService input)
    {
        _input = input;
    }

    public IReadOnlyList<WindowInfo> ListWindows()
    {
        var list = new List<WindowInfo>();
        NativeMethods.EnumWindows((hWnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hWnd)) return true;
            var length = NativeMethods.GetWindowTextLength(hWnd);
            if (length <= 0) return true;
            var sb = new StringBuilder(length + 2);
            NativeMethods.GetWindowText(hWnd, sb, sb.Capacity);
            var title = sb.ToString();
            if (string.IsNullOrWhiteSpace(title)) return true;

            NativeMethods.GetWindowThreadProcessId(hWnd, out var pid);
            var process = string.Empty;
            try { process = Process.GetProcessById((int)pid).ProcessName; } catch { }
            NativeMethods.GetWindowRect(hWnd, out var rect);
            list.Add(new WindowInfo
            {
                Handle = hWnd.ToInt64(),
                Title = title,
                Process = process,
                ProcessId = (int)pid,
                X = rect.Left,
                Y = rect.Top,
                Width = rect.Width,
                Height = rect.Height
            });
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public WindowInfo? FindWindow(string? titleContains = null, string? process = null)
    {
        var titleNeedle = (titleContains ?? string.Empty).Trim();
        var processNeedle = NormalizeProcess(process);
        if (titleNeedle.Length == 0 && processNeedle.Length == 0) return null;

        var matches = ListWindows().Where(w =>
            (titleNeedle.Length == 0 || w.Title.Contains(titleNeedle, StringComparison.OrdinalIgnoreCase)) &&
            (processNeedle.Length == 0 || NormalizeProcess(w.Process).Contains(processNeedle, StringComparison.OrdinalIgnoreCase) ||
             NormalizeProcess(w.Process) == processNeedle)).ToList();

        if (matches.Count == 0) return null;
        var foreground = NativeMethods.GetForegroundWindow().ToInt64();
        return matches.FirstOrDefault(w => w.Handle == foreground) ?? matches.OrderByDescending(w => w.Width * (long)w.Height).First();
    }

    public WindowInfo? FocusWindow(string? titleContains = null, string? process = null)
    {
        var window = FindWindow(titleContains, process);
        if (window is null) return null;
        FocusHandle(new IntPtr(window.Handle));
        return window;
    }

    public bool FocusHandle(IntPtr hWnd)
    {
        if (!NativeMethods.IsWindow(hWnd)) return false;
        var foreground = NativeMethods.GetForegroundWindow();
        var foregroundThread = NativeMethods.GetWindowThreadProcessId(foreground, out _);
        var targetThread = NativeMethods.GetWindowThreadProcessId(hWnd, out _);
        var currentThread = NativeMethods.GetCurrentThreadId();

        var attachedForeground = false;
        var attachedTarget = false;
        try
        {
            if (foregroundThread != 0 && foregroundThread != currentThread)
                attachedForeground = NativeMethods.AttachThreadInput(currentThread, foregroundThread, true);
            if (targetThread != 0 && targetThread != currentThread && targetThread != foregroundThread)
                attachedTarget = NativeMethods.AttachThreadInput(currentThread, targetThread, true);

            if (NativeMethods.IsIconic(hWnd)) NativeMethods.ShowWindow(hWnd, NativeMethods.SW_RESTORE);
            else NativeMethods.ShowWindow(hWnd, NativeMethods.SW_SHOW);
            NativeMethods.BringWindowToTop(hWnd);
            var ok = NativeMethods.SetForegroundWindow(hWnd);
            return ok || NativeMethods.GetForegroundWindow() == hWnd;
        }
        finally
        {
            if (attachedTarget) NativeMethods.AttachThreadInput(currentThread, targetThread, false);
            if (attachedForeground) NativeMethods.AttachThreadInput(currentThread, foregroundThread, false);
        }
    }

    public WindowInfo? GetForegroundWindowInfo()
    {
        var hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        NativeMethods.GetWindowTextLength(hwnd);
        var sb = new StringBuilder(512);
        NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        var proc = string.Empty;
        try { proc = Process.GetProcessById((int)pid).ProcessName; } catch { }
        NativeMethods.GetWindowRect(hwnd, out var rect);
        return new WindowInfo
        {
            Handle = hwnd.ToInt64(),
            Title = sb.ToString(),
            Process = proc,
            ProcessId = (int)pid,
            X = rect.Left,
            Y = rect.Top,
            Width = rect.Width,
            Height = rect.Height
        };
    }

    public Process LaunchApp(string path, IEnumerable<string>? args = null, bool waitForWindow = false)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("launch_app requires a path.");
        var psi = new ProcessStartInfo
        {
            FileName = path.Trim(),
            UseShellExecute = true
        };
        var argList = args?.Where(a => a is not null).ToList();
        if (argList is { Count: > 0 }) psi.Arguments = string.Join(" ", argList.Select(QuoteArgument));

        var process = Process.Start(psi) ?? throw new InvalidOperationException($"Windows did not start '{path}'.");
        if (!waitForWindow) return process;

        var expectedName = NormalizeProcess(Path.GetFileNameWithoutExtension(path.Trim()));
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                if (!process.HasExited && process.MainWindowHandle != IntPtr.Zero) return process;
            }
            catch { }

            if (expectedName.Length > 2)
            {
                var match = FindWindow(process: expectedName);
                if (match is not null) return process;
            }

            Thread.Sleep(200);
        }

        throw new TimeoutException($"Launched '{path}' but no window appeared within 10 seconds.");
    }

    public bool CloseWindow(string? titleContains = null, string? process = null)
    {
        var window = FindWindow(titleContains, process);
        if (window is null) return false;
        return NativeMethods.PostMessage(new IntPtr(window.Handle), NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    public string SetWindowState(string action, string? titleContains = null, string? process = null)
    {
        var window = FindWindow(titleContains, process);
        if (window is null) throw new InvalidOperationException($"No window matches title '{titleContains}' / process '{process}'.");
        var hwnd = new IntPtr(window.Handle);
        FocusHandle(hwnd);
        Thread.Sleep(120);

        switch ((action ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "minimize":
            case "minimise":
                NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_MINIMIZE);
                return $"Minimized {window.Title}";
            case "maximize":
            case "maximise":
                NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_MAXIMIZE);
                return $"Maximized {window.Title}";
            case "restore":
                NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_RESTORE);
                return $"Restored {window.Title}";
            case "fullscreen":
                _input.PressKey("F11");
                return $"Toggled fullscreen on {window.Title}";
            case "tile_left":
                _input.PressKey("WIN+LEFT");
                return $"Tiled {window.Title} left";
            case "tile_right":
                _input.PressKey("WIN+RIGHT");
                return $"Tiled {window.Title} right";
            default:
                throw new ArgumentException($"Unknown window_state action '{action}'.");
        }
    }

    public void SwitchApp() => _input.PressKey("ALT+TAB");
    public void ShowDesktop() => _input.PressKey("WIN+D");

    private static string NormalizeProcess(string? value)
    {
        var v = (value ?? string.Empty).Trim().TrimEnd(':', '/');
        var slash = v.LastIndexOfAny(new[] { '\\', '/' });
        if (slash >= 0) v = v[(slash + 1)..];
        if (v.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) v = v[..^4];
        return v;
    }

    private static string QuoteArgument(string arg) =>
        arg.Length > 0 && !arg.Any(char.IsWhiteSpace) && !arg.Contains('"') ? arg : "\"" + arg.Replace("\"", "\\\"") + "\"";
}
