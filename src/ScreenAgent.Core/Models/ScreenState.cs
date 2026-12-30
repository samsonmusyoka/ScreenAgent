using System.Drawing;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScreenAgent.Core.Models;

public readonly record struct RectD(double X, double Y, double Width, double Height)
{
    public double CenterX => X + Width / 2.0;
    public double CenterY => Y + Height / 2.0;
    public bool IsEmpty => Width <= 0 || Height <= 0;
    public bool Contains(double px, double py) => px >= X && px <= X + Width && py >= Y && py <= Y + Height;
    public bool Intersects(RectD other) => !(other.X > X + Width || other.X + other.Width < X || other.Y > Y + Height || other.Y + other.Height < Y);
}

public sealed class ActiveWindowInfo
{
    [JsonPropertyName("title")] public string Title { get; set; } = string.Empty;
    [JsonPropertyName("process")] public string Process { get; set; } = string.Empty;
    [JsonPropertyName("bounds")] public RectD Bounds { get; set; }
    [JsonPropertyName("handle")] public long Handle { get; set; }
}

public sealed class InteractiveElement
{
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("type")] public string Type { get; set; } = "Unknown";
    [JsonPropertyName("bounds")] public RectD Bounds { get; set; }
    [JsonPropertyName("isEnabled")] public bool IsEnabled { get; set; } = true;
    [JsonPropertyName("automationId")] public string? AutomationId { get; set; }
    [JsonPropertyName("value")] public string? Value { get; set; }
}

public sealed class OcrLineResult
{
    [JsonPropertyName("text")] public string Text { get; set; } = string.Empty;
    [JsonPropertyName("bounds")] public RectD Bounds { get; set; }
}

/// <summary>Merged OCR + UI Automation snapshot of the desktop at one point in time.</summary>
public sealed class ScreenState
{
    [JsonPropertyName("capturedAtUtc")] public DateTimeOffset CapturedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    [JsonPropertyName("activeWindow")] public ActiveWindowInfo ActiveWindow { get; set; } = new();
    [JsonPropertyName("url")] public string Url { get; set; } = string.Empty;
    [JsonPropertyName("visibleText")] public string VisibleText { get; set; } = string.Empty;
    [JsonPropertyName("ocrText")] public string OcrText { get; set; } = string.Empty;
    [JsonPropertyName("interactiveElements")] public List<InteractiveElement> InteractiveElements { get; set; } = new();
    [JsonPropertyName("focusedElement")] public InteractiveElement? FocusedElement { get; set; }
    [JsonPropertyName("ocrLines")] public List<OcrLineResult> OcrLines { get; set; } = new();
    [JsonPropertyName("screenBounds")] public RectD ScreenBounds { get; set; }
    [JsonPropertyName("warnings")] public List<string> Warnings { get; set; } = new();

    [JsonIgnore] public string ActiveWindowTitle => ActiveWindow.Title;
    [JsonIgnore] public string ActiveWindowProcess => ActiveWindow.Process;

    public string AllText => string.IsNullOrWhiteSpace(VisibleText) ? OcrText : VisibleText;

    public string ToCompactJson() => JsonSerializer.Serialize(new
    {
        activeWindow = new { title = ActiveWindow.Title, process = ActiveWindow.Process, bounds = ActiveWindow.Bounds },
        url = Url,
        visibleText = Truncate(VisibleText, 6000),
        focusedElement = FocusedElement is null ? null : new { name = FocusedElement.Name, type = FocusedElement.Type },
        interactiveElements = InteractiveElements.Take(80).Select(e => new { name = e.Name, type = e.Type, bounds = e.Bounds, isEnabled = e.IsEnabled })
    }, ActionJson.Options);

    public string ToPromptText(int maxChars = 6000)
    {
        var lines = new List<string>
        {
            $"Active window: \"{ActiveWindow.Title}\" (process: {ActiveWindow.Process})",
            $"URL: {(string.IsNullOrWhiteSpace(Url) ? "(unknown)" : Url)}",
            $"Focused element: {(FocusedElement is null ? "(none)" : $"{FocusedElement.Type} \"{FocusedElement.Name}\"")}",
            "Visible text:",
            Truncate(VisibleText, maxChars / 2),
            "Interactive elements:"
        };
        foreach (var e in InteractiveElements.Take(60))
        {
            var center = $"({(int)e.Bounds.CenterX},{(int)e.Bounds.CenterY})";
            lines.Add($"- [{e.Type}] \"{Truncate(e.Name, 100)}\" at {center} enabled={e.IsEnabled}");
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string Truncate(string? value, int max)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Length <= max ? value : value[..max] + "…";
    }
}

public sealed class VoiceSettings
{
    public string SttEngine { get; set; } = "vosk";
    public string VoskModelPath { get; set; } = string.Empty;
    public string TtsVoice { get; set; } = string.Empty;
    public int TtsRate { get; set; } = 0;
    public string VoiceHotkey { get; set; } = "Ctrl+Alt+Space";
    public string ReadAloudHotkey { get; set; } = "Ctrl+Alt+R";
}

public sealed class HotkeySettings
{
    public string VoiceHotkey { get; set; } = "Ctrl+Alt+Space";
    public string ReadAloudHotkey { get; set; } = "Ctrl+Alt+R";
}

public sealed class RateLimitSettings
{
    public int TotalActionsPerMinute { get; set; } = 30;
    public int ClicksPerMinute { get; set; } = 20;
    public int LikesPerMinute { get; set; } = 3;
    public int TypedCharactersPerMinute { get; set; } = 400;
    public int ScriptExecutionsPerMinute { get; set; } = 2;
}

/// <summary>User-editable settings. Rate limits and safety gates can be lowered but never raised above the hard caps.</summary>
public sealed class AppSettings
{
    public string BaseUrl { get; set; } = "https://api.openai.com/v1";
    public string Model { get; set; } = "gpt-4o-mini";
    public string VisionModel { get; set; } = "gpt-4o-mini";
    public double Temperature { get; set; } = 0.1;
    public string ProviderPreset { get; set; } = "OpenAI";

    /// <summary>DPAPI-protected API key persisted on disk. Use SettingsService.GetApiKey() to read it.</summary>
    public string EncryptedApiKey { get; set; } = string.Empty;
    [JsonIgnore] public string ApiKey { get; set; } = string.Empty;

    public VoiceSettings Voice { get; set; } = new();
    public HotkeySettings Hotkeys { get; set; } = new();
    public RateLimitSettings RateLimits { get; set; } = new();

    public double CaptureIntervalSeconds { get; set; } = 2.0;
    public string OcrLanguage { get; set; } = "auto";
    public bool DryRun { get; set; }
    public bool RequireConfirmation { get; set; } = true;
    public int AgentLoopMaxSteps { get; set; } = 12;
    public bool AutoScrollEnabled { get; set; }
    public int AutoScrollIntervalMs { get; set; } = 3000;
    public bool StartCaptureOnLaunch { get; set; } = true;
    public bool UseFlaUiForAutomation { get; set; } = true;

    public AppSettings Clone()
    {
        return new AppSettings
        {
            BaseUrl = BaseUrl,
            Model = Model,
            VisionModel = VisionModel,
            Temperature = Temperature,
            ProviderPreset = ProviderPreset,
            EncryptedApiKey = EncryptedApiKey,
            ApiKey = ApiKey,
            Voice = new VoiceSettings
            {
                SttEngine = Voice.SttEngine,
                VoskModelPath = Voice.VoskModelPath,
                TtsVoice = Voice.TtsVoice,
                TtsRate = Voice.TtsRate,
                VoiceHotkey = Voice.VoiceHotkey,
                ReadAloudHotkey = Voice.ReadAloudHotkey
            },
            Hotkeys = new HotkeySettings { VoiceHotkey = Hotkeys.VoiceHotkey, ReadAloudHotkey = Hotkeys.ReadAloudHotkey },
            RateLimits = new RateLimitSettings
            {
                TotalActionsPerMinute = RateLimits.TotalActionsPerMinute,
                ClicksPerMinute = RateLimits.ClicksPerMinute,
                LikesPerMinute = RateLimits.LikesPerMinute,
                TypedCharactersPerMinute = RateLimits.TypedCharactersPerMinute,
                ScriptExecutionsPerMinute = RateLimits.ScriptExecutionsPerMinute
            },
            CaptureIntervalSeconds = CaptureIntervalSeconds,
            OcrLanguage = OcrLanguage,
            DryRun = DryRun,
            RequireConfirmation = RequireConfirmation,
            AgentLoopMaxSteps = AgentLoopMaxSteps,
            AutoScrollEnabled = AutoScrollEnabled,
            AutoScrollIntervalMs = AutoScrollIntervalMs,
            StartCaptureOnLaunch = StartCaptureOnLaunch,
            UseFlaUiForAutomation = UseFlaUiForAutomation
        };
    }
}

public static class LogLevels
{
    public const string Info = "info";
    public const string Warn = "warn";
    public const string Error = "error";
    public const string Action = "action";
    public const string DryRun = "dry-run";
}

public sealed class LogEntry
{
    [JsonPropertyName("timestampUtc")] public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
    [JsonPropertyName("level")] public string Level { get; set; } = LogLevels.Info;
    [JsonPropertyName("category")] public string Category { get; set; } = "app";
    [JsonPropertyName("message")] public string Message { get; set; } = string.Empty;
    [JsonPropertyName("actionType")] public string? ActionType { get; set; }
    [JsonPropertyName("success")] public bool? Success { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("observedState")] public string? ObservedState { get; set; }
    [JsonPropertyName("durationMs")] public long? DurationMs { get; set; }

    public string ToDisplayString()
    {
        var local = TimestampUtc.ToLocalTime().ToString("HH:mm:ss");
        var success = Success switch { true => " ✓", false => " ✗", _ => string.Empty };
        return $"[{local}] {Level.ToUpperInvariant(),-7} {Message}{success}";
    }
}

public sealed class ScheduledJob
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset DueTimeUtc { get; set; }
    public ActionPlan Plan { get; set; } = new();
    public RepeatSpec? Repeat { get; set; }
    public bool Paused { get; set; }
    public string Summary { get; set; } = string.Empty;
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastRunUtc { get; set; }
    public int RunCount { get; set; }
}

public sealed class ConfirmationRequest
{
    public string Title { get; set; } = "Confirm action";
    public string Message { get; set; } = string.Empty;
    public string? ActionJson { get; set; }
    public bool Forced { get; set; }
}

public enum UserPromptChoice
{
    Retry,
    Skip,
    Abort
}

public sealed class UserPromptRequest
{
    public string Title { get; set; } = "Action failed";
    public string Message { get; set; } = string.Empty;
    public string SuggestionRetry { get; set; } = "Retry the action";
    public string SuggestionSkip { get; set; } = "Skip and continue";
}

public sealed class PlanExecutionResult
{
    public bool Success { get; set; }
    public bool Cancelled { get; set; }
    public string Message { get; set; } = string.Empty;
    public string? Output { get; set; }
    public int ActionsExecuted { get; set; }
    public int ActionsFailed { get; set; }
    public TimeSpan Duration { get; set; }
    public List<LogEntry> Entries { get; set; } = new();
}

public sealed class ActionOutcome
{
    public bool Success { get; set; } = true;
    public bool Skipped { get; set; }
    public bool AbortPlan { get; set; }
    public string? Error { get; set; }
    public string? Output { get; set; }

    public static ActionOutcome Ok(string? output = null) => new() { Success = true, Output = output };
    public static ActionOutcome Fail(string error) => new() { Success = false, Error = error };
    public static ActionOutcome Skip(string? reason = null) => new() { Success = true, Skipped = true, Output = reason };
}

public sealed class AgentLoopStep
{
    public int Step { get; set; }
    public string Thought { get; set; } = string.Empty;
    public PlannedAction? Action { get; set; }
    public bool Done { get; set; }
    public string? Result { get; set; }
}

public sealed class AgentLoopResult
{
    public bool Success { get; set; }
    public bool Done { get; set; }
    public int Steps { get; set; }
    public string Message { get; set; } = string.Empty;
    public List<AgentLoopStep> Trace { get; set; } = new();
}

public sealed class CaptureSnapshot
{
    public ScreenState State { get; set; } = new();
    public Bitmap? Frame { get; set; }
    public byte[]? Jpeg { get; set; }
    public System.Windows.Media.Imaging.BitmapSource? Thumbnail { get; set; }
}
