using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using ScreenAgent.Core.Models;

namespace ScreenAgent.Core.Services;

public sealed class UiaSnapshot
{
    public ActiveWindowInfo ActiveWindow { get; set; } = new();
    public string Url { get; set; } = string.Empty;
    public string VisibleText { get; set; } = string.Empty;
    public List<InteractiveElement> Elements { get; set; } = new();
    public InteractiveElement? FocusedElement { get; set; }
}

/// <summary>Reads the foreground window's UI Automation tree (System.Windows.Automation) into a compact snapshot.</summary>
public sealed class UiAutomationService
{
    private const int MaxElements = 350;
    private const int MaxDepth = 7;
    private const int MaxTextChars = 12000;
    private static readonly Regex UrlLike = new(@"^(https?://|[\w-]+\.[a-z]{2,})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> InteractiveRoles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Button", "Hyperlink", "Edit", "CheckBox", "RadioButton", "ComboBox", "ListItem", "MenuItem", "TabItem",
        "TreeItem", "Slider", "Spinner", "SplitButton", "DataItem", "Thumb", "Custom", "Image", "Group"
    };

    private readonly object _gate = new();

    public UiaSnapshot Snapshot()
    {
        lock (_gate)
        {
            var snapshot = new UiaSnapshot();
            var hwnd = NativeMethods.GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return snapshot;

            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            NativeMethods.GetWindowRect(hwnd, out var rect);
            var title = string.Empty;
            var processName = string.Empty;
            try
            {
                var process = Process.GetProcessById((int)pid);
                processName = process.ProcessName;
                title = process.MainWindowTitle;
            }
            catch { }

            if (string.IsNullOrEmpty(title))
            {
                var sb = new StringBuilder(512);
                NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
                title = sb.ToString();
            }

            snapshot.ActiveWindow = new ActiveWindowInfo
            {
                Title = title,
                Process = processName,
                Handle = hwnd.ToInt64(),
                Bounds = new RectD(rect.Left, rect.Top, rect.Width, rect.Height)
            };

            AutomationElement? root;
            try { root = AutomationElement.FromHandle(hwnd); }
            catch { return snapshot; }
            if (root is null) return snapshot;

            var text = new StringBuilder();
            var elements = new List<InteractiveElement>();
            string? addressBarValue = null;
            var focusedHandle = IntPtr.Zero;
            try { focusedHandle = AutomationElement.FocusedElement?.Current.NativeWindowHandle ?? IntPtr.Zero; } catch { }

            try
            {
                Walk(root, 0, snapshot, text, elements, ref addressBarValue);
            }
            catch
            {
                // UIA trees can disappear mid-walk; keep whatever was collected.
            }

            snapshot.Elements = elements;
            snapshot.VisibleText = text.ToString().Trim();
            snapshot.Url = DetectUrl(addressBarValue, snapshot.ActiveWindow, elements);

            try
            {
                var focused = AutomationElement.FocusedElement;
                if (focused is not null)
                {
                    var info = ToElement(focused, out _);
                    if (info is not null) snapshot.FocusedElement = info;
                }
            }
            catch { }

            return snapshot;
        }
    }

    private void Walk(AutomationElement element, int depth, UiaSnapshot snapshot, StringBuilder text,
        List<InteractiveElement> elements, ref string? addressBarValue)
    {
        if (depth > MaxDepth || elements.Count >= MaxElements) return;

        AutomationElement? child = null;
        try { child = TreeWalker.ControlViewWalker.GetFirstChild(element); } catch { }

        while (child is not null && elements.Count < MaxElements)
        {
            var info = ToElement(child, out var role);
            string? value = null;
            try
            {
                if (child.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) && pattern is ValuePattern vp)
                {
                    value = vp.Current.Value;
                    info ??= new InteractiveElement
                    {
                        Name = string.Empty,
                        Type = role,
                        Bounds = SafeBounds(child),
                        IsEnabled = SafeEnabled(child),
                        AutomationId = SafeAutomationId(child),
                        Value = value
                    };
                }
            }
            catch { }

            if (info is not null)
            {
                info.Value ??= value;
                var type = info.Type;
                var isAddressBar = IsAddressBar(child, info, role);
                if (isAddressBar && !string.IsNullOrWhiteSpace(value))
                    addressBarValue ??= value.Trim();

                var interactive = InteractiveRoles.Contains(type) ||
                                  (!string.IsNullOrWhiteSpace(info.Name) && type is not ("Text" or "Document" or "Pane" or "Window")) ||
                                  type is "Edit" or "Document" or "Text";
                if (interactive && (info.Bounds.Width > 1 && info.Bounds.Height > 1))
                {
                    if (type is "Edit" or "Document" or "Text" or "ListItem" or "DataItem")
                    {
                        var textValue = !string.IsNullOrWhiteSpace(value) ? value : info.Name;
                        if (!string.IsNullOrWhiteSpace(textValue) && text.Length < MaxTextChars)
                        {
                            text.AppendLine(textValue.Trim());
                        }
                    }

                    var include = type is not ("Text" or "Document" or "Pane" or "Window" or "Group")
                                  || !string.IsNullOrWhiteSpace(info.Name);
                    if (include)
                    {
                        // Only list truly actionable controls; long text documents stay in VisibleText.
                        if (type is not ("Text" or "Document"))
                            elements.Add(info);
                    }
                }
                else if (!string.IsNullOrWhiteSpace(info.Name) && type is "Text" or "Document" && text.Length < MaxTextChars)
                {
                    text.AppendLine(info.Name);
                }
            }

            Walk(child, depth + 1, snapshot, text, elements, ref addressBarValue);
            try { child = TreeWalker.ControlViewWalker.GetNextSibling(child); }
            catch { break; }
        }
    }

    private static InteractiveElement? ToElement(AutomationElement element, out string role)
    {
        role = "Unknown";
        try
        {
            var current = element.Current;
            role = current.ControlType?.ProgrammaticName?.Replace("ControlType.", string.Empty, StringComparison.Ordinal) ?? "Unknown";
            var name = current.Name ?? string.Empty;
            var bounds = current.BoundingRectangle;
            if (bounds.IsEmpty || double.IsInfinity(bounds.X) || double.IsInfinity(bounds.Y)) return null;
            var info = new InteractiveElement
            {
                Name = name.Trim(),
                Type = role,
                Bounds = new RectD(bounds.X, bounds.Y, bounds.Width, bounds.Height),
                IsEnabled = current.IsEnabled,
                AutomationId = string.IsNullOrWhiteSpace(current.AutomationId) ? null : current.AutomationId
            };

            if (string.IsNullOrWhiteSpace(info.Name) && role is not ("Edit" or "ComboBox" or "Slider" or "Spinner"))
                return role is "Button" or "Hyperlink" or "CheckBox" or "RadioButton" or "MenuItem" or "TabItem" or "ListItem" or "Custom" ? info : null;
            if (current.IsOffscreen) return null;
            return info;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsAddressBar(AutomationElement element, InteractiveElement info, string role)
    {
        if (!string.Equals(role, "Edit", StringComparison.OrdinalIgnoreCase)) return false;
        var id = info.AutomationId ?? string.Empty;
        var name = info.Name ?? string.Empty;
        return id.Contains("address", StringComparison.OrdinalIgnoreCase) ||
               id.Contains("urlbar", StringComparison.OrdinalIgnoreCase) ||
               id.Equals("edit", StringComparison.OrdinalIgnoreCase) && name.Contains("address", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("address bar", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("search or type url", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("address and search", StringComparison.OrdinalIgnoreCase);
    }

    private static string DetectUrl(string? addressBarValue, ActiveWindowInfo active, List<InteractiveElement> elements)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(addressBarValue)) candidates.Add(addressBarValue.Trim());
        foreach (var e in elements)
        {
            if (string.Equals(e.Type, "Edit", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(e.Value) && UrlLike.IsMatch(e.Value.Trim()))
                candidates.Add(e.Value.Trim());
        }

        foreach (var candidate in candidates)
        {
            if (!UrlLike.IsMatch(candidate)) continue;
            var url = candidate.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? candidate : "https://" + candidate;
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.Contains('.') &&
                !uri.Host.Contains("google.com", StringComparison.OrdinalIgnoreCase) || candidate.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                return url;
        }

        return string.Empty;
    }

    private static RectD SafeBounds(AutomationElement element)
    {
        try
        {
            var r = element.Current.BoundingRectangle;
            return r.IsEmpty ? default : new RectD(r.X, r.Y, r.Width, r.Height);
        }
        catch { return default; }
    }

    private static bool SafeEnabled(AutomationElement element)
    {
        try { return element.Current.IsEnabled; } catch { return true; }
    }

    private static string? SafeAutomationId(AutomationElement element)
    {
        try { return string.IsNullOrWhiteSpace(element.Current.AutomationId) ? null : element.Current.AutomationId; } catch { return null; }
    }
}
