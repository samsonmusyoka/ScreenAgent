using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScreenAgent.Core.Models;

/// <summary>Top-level plan returned by the CommandEnhancer and consumed by the ActionExecutor.</summary>
public sealed class ActionPlan
{
    [JsonPropertyName("intent")] public string Intent { get; set; } = string.Empty;
    [JsonPropertyName("schedule")] public ScheduleSpec? Schedule { get; set; }
    [JsonPropertyName("actions")] public List<PlannedAction> Actions { get; set; } = new();
    [JsonPropertyName("requiresConfirmation")] public bool RequiresConfirmation { get; set; }
    [JsonPropertyName("explanation")] public string Explanation { get; set; } = string.Empty;
}

public sealed class ScheduleSpec
{
    [JsonPropertyName("delaySeconds")] public double? DelaySeconds { get; set; }
    [JsonPropertyName("at")] public string? At { get; set; }
    [JsonPropertyName("repeat")] public RepeatSpec? Repeat { get; set; }
}

public sealed class RepeatSpec
{
    [JsonPropertyName("everySeconds")] public double EverySeconds { get; set; }
    [JsonPropertyName("untilUtc")] public string? UntilUtc { get; set; }
}

public sealed class VerifySpec
{
    [JsonPropertyName("textVisible")] public string? TextVisible { get; set; }
    [JsonPropertyName("elementPresent")] public string? ElementPresent { get; set; }
    [JsonPropertyName("urlContains")] public string? UrlContains { get; set; }
    [JsonPropertyName("timeoutMs")] public int TimeoutMs { get; set; } = 8000;
}

public sealed class RetrySpec
{
    [JsonPropertyName("maxAttempts")] public int MaxAttempts { get; set; } = 2;
    [JsonPropertyName("backoffMs")] public int BackoffMs { get; set; } = 500;
}

public sealed class ConditionSpec
{
    [JsonPropertyName("textVisible")] public string? TextVisible { get; set; }
    [JsonPropertyName("urlContains")] public string? UrlContains { get; set; }
    [JsonPropertyName("windowTitle")] public string? WindowTitle { get; set; }
    [JsonPropertyName("elementPresent")] public string? ElementPresent { get; set; }
}

public sealed class ScrollUntilSpec
{
    [JsonPropertyName("endOfPage")] public bool EndOfPage { get; set; }
    [JsonPropertyName("maxScrolls")] public int MaxScrolls { get; set; } = 50;
}

public sealed class RegionSpec
{
    [JsonPropertyName("x")] public int X { get; set; }
    [JsonPropertyName("y")] public int Y { get; set; }
    [JsonPropertyName("w")] public int W { get; set; }
    [JsonPropertyName("h")] public int H { get; set; }
    /// <summary>When set to "focused" or "focused_window" the region is resolved to the foreground window.</summary>
    [JsonPropertyName("window")] public string? Window { get; set; }
}

/// <summary>
/// A single action. The typed properties cover the entire Section 5 schema; unknown future fields are
/// preserved in <see cref="Extra"/> so custom primitives survive round-tripping.
/// </summary>
public sealed class PlannedAction
{
    [JsonPropertyName("type")] public string Type { get; set; } = string.Empty;
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("verify")] public VerifySpec? Verify { get; set; }
    [JsonPropertyName("retry")] public RetrySpec? Retry { get; set; }
    [JsonPropertyName("onFail")] public string? OnFail { get; set; }
    [JsonPropertyName("confirm")] public bool? Confirm { get; set; }

    // Navigation / windows / files
    [JsonPropertyName("url")] public string? Url { get; set; }
    [JsonPropertyName("engine")] public string? Engine { get; set; }
    [JsonPropertyName("query")] public string? Query { get; set; }
    [JsonPropertyName("history")] public string? History { get; set; }
    [JsonPropertyName("add")] public bool? Add { get; set; }
    [JsonPropertyName("title")] public string? Title { get; set; }
    [JsonPropertyName("titleContains")] public string? TitleContains { get; set; }
    [JsonPropertyName("process")] public string? Process { get; set; }
    [JsonPropertyName("path")] public string? Path { get; set; }
    [JsonPropertyName("args")] public List<string>? Args { get; set; }
    [JsonPropertyName("waitForWindow")] public bool? WaitForWindow { get; set; }
    [JsonPropertyName("action")] public string? Action { get; set; }
    [JsonPropertyName("to")] public JsonElement? To { get; set; }

    // Pointer
    [JsonPropertyName("x")] public int? X { get; set; }
    [JsonPropertyName("y")] public int? Y { get; set; }
    [JsonPropertyName("smooth")] public bool? Smooth { get; set; }
    [JsonPropertyName("button")] public string? Button { get; set; }
    [JsonPropertyName("count")] public int? Count { get; set; }
    [JsonPropertyName("text")] public string? Text { get; set; }
    [JsonPropertyName("index")] public int? Index { get; set; }
    [JsonPropertyName("role")] public string? Role { get; set; }
    [JsonPropertyName("near")] public JsonElement? Near { get; set; }
    [JsonPropertyName("description")] public string? Description { get; set; }
    [JsonPropertyName("from")] public JsonElement? From { get; set; }
    [JsonPropertyName("durationMs")] public int? DurationMs { get; set; }
    [JsonPropertyName("direction")] public string? Direction { get; set; }
    [JsonPropertyName("amount")] public int? Amount { get; set; }
    [JsonPropertyName("at")] public JsonElement? At { get; set; }
    [JsonPropertyName("until")] public ScrollUntilSpec? Until { get; set; }

    // Keyboard / clipboard / media
    [JsonPropertyName("keys")] public JsonElement? Keys { get; set; }
    [JsonPropertyName("sequence")] public List<string>? Sequence { get; set; }
    [JsonPropertyName("into")] public string? Into { get; set; }
    [JsonPropertyName("seconds")] public double? Seconds { get; set; }
    [JsonPropertyName("level")] public int? Level { get; set; }
    [JsonPropertyName("target")] public string? Target { get; set; }
    [JsonPropertyName("op")] public string? Op { get; set; }
    [JsonPropertyName("app")] public string? App { get; set; }

    // Flow control
    [JsonPropertyName("ms")] public int? Ms { get; set; }
    [JsonPropertyName("timeoutMs")] public int? TimeoutMs { get; set; }
    [JsonPropertyName("condition")] public ConditionSpec? Condition { get; set; }
    [JsonPropertyName("then")] public List<PlannedAction>? Then { get; set; }
    [JsonPropertyName("else")] public List<PlannedAction>? Else { get; set; }
    [JsonPropertyName("actions")] public List<PlannedAction>? Actions { get; set; }
    [JsonPropertyName("catch")] public List<PlannedAction>? Catch { get; set; }
    [JsonPropertyName("finally")] public List<PlannedAction>? Finally { get; set; }
    [JsonPropertyName("matching")] public string? Matching { get; set; }
    [JsonPropertyName("max")] public int? Max { get; set; }

    // Scripts / system / agent loop / custom
    [JsonPropertyName("language")] public string? Language { get; set; }
    [JsonPropertyName("script")] public string? Script { get; set; }
    [JsonPropertyName("delaySeconds")] public double? DelaySeconds { get; set; }
    [JsonPropertyName("repeat")] public RepeatSpec? Repeat { get; set; }
    [JsonPropertyName("goal")] public string? Goal { get; set; }
    [JsonPropertyName("maxSteps")] public int? MaxSteps { get; set; }
    [JsonPropertyName("stopWhen")] public string? StopWhen { get; set; }
    [JsonPropertyName("speak")] public bool? Speak { get; set; }
    [JsonPropertyName("region")] public RegionSpec? Region { get; set; }
    [JsonPropertyName("question")] public string? Question { get; set; }
    [JsonPropertyName("params")] public Dictionary<string, JsonElement>? Params { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    public string OnFailMode => string.IsNullOrWhiteSpace(OnFail) ? "abort" : OnFail.Trim().ToLowerInvariant();
}

public static class ActionJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = false
    };

    public static readonly JsonSerializerOptions PrettyOptions = new(ActionJson.Options) { WriteIndented = true };

    public static string Serialize(ActionPlan plan, bool pretty = true) =>
        JsonSerializer.Serialize(plan, pretty ? PrettyOptions : Options);

    public static string Serialize(PlannedAction action, bool pretty = true) =>
        JsonSerializer.Serialize(action, pretty ? PrettyOptions : Options);

    public static ActionPlan? DeserializePlan(string json) =>
        JsonSerializer.Deserialize<ActionPlan>(json, Options);

    public static PlannedAction? DeserializeAction(string json) =>
        JsonSerializer.Deserialize<PlannedAction>(json, Options);

    /// <summary>Extracts the first balanced JSON object from text that may contain prose or code fences.</summary>
    public static string? ExtractJsonObject(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = raw.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewline = text.IndexOf('\n');
            if (firstNewline >= 0) text = text[(firstNewline + 1)..];
            var fence = text.LastIndexOf("```", StringComparison.Ordinal);
            if (fence >= 0) text = text[..fence];
            text = text.Trim();
        }

        var start = text.IndexOf('{');
        if (start < 0) return null;
        var depth = 0;
        var inString = false;
        var escape = false;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (escape) escape = false;
                else if (c == '\\') escape = true;
                else if (c == '"') inString = false;
                continue;
            }

            if (c == '"') inString = true;
            else if (c == '{') depth++;
            else if (c == '}')
            {
                depth--;
                if (depth == 0) return text[start..(i + 1)];
            }
        }

        return null;
    }
}

/// <summary>All primitives defined by the Section 5 schema.</summary>
public static class ActionTypes
{
    public const string DescribeScreen = "describe_screen";
    public const string ReadScreen = "read_screen";
    public const string AskLlm = "ask_llm";
    public const string AgentLoop = "agent_loop";

    public const string OpenUrl = "open_url";
    public const string Search = "search";
    public const string Navigate = "navigate";
    public const string OpenTab = "open_tab";
    public const string CloseTab = "close_tab";
    public const string Bookmark = "bookmark";

    public const string ListWindows = "list_windows";
    public const string FocusWindow = "focus_window";
    public const string LaunchApp = "launch_app";
    public const string CloseWindow = "close_window";
    public const string WindowState = "window_state";
    public const string SwitchApp = "switch_app";
    public const string Desktop = "desktop";

    public const string MoveMouse = "move_mouse";
    public const string ClickAt = "click_at";
    public const string ClickText = "click_text";
    public const string ClickVision = "click_vision";
    public const string Drag = "drag";
    public const string Hover = "hover";
    public const string Scroll = "scroll";

    public const string TypeText = "type_text";
    public const string PressKey = "press_key";
    public const string HotkeySequence = "hotkey_sequence";
    public const string SelectAll = "select_all";
    public const string ClearField = "clear_field";
    public const string Paste = "paste";
    public const string Copy = "copy";
    public const string Cut = "cut";

    public const string Media = "media";
    public const string Volume = "volume";
    public const string Brightness = "brightness";
    public const string PlayLocal = "play_local";

    public const string ClipboardSet = "clipboard_set";
    public const string ClipboardGet = "clipboard_get";
    public const string File = "file";
    public const string OpenFile = "open_file";

    public const string Like = "like";
    public const string Comment = "comment";
    public const string Share = "share";
    public const string Follow = "follow";
    public const string Unfollow = "unfollow";
    public const string Subscribe = "subscribe";
    public const string SendMessage = "send_message";

    public const string Wait = "wait";
    public const string WaitForText = "wait_for_text";
    public const string WaitForElement = "wait_for_element";
    public const string WaitForUrl = "wait_for_url";
    public const string If = "if";
    public const string Loop = "loop";
    public const string ForEachElement = "for_each_element";
    public const string Try = "try";
    public const string Sequence = "sequence";

    public const string ExecuteScript = "execute_script";
    public const string System = "system";
    public const string Screenshot = "screenshot";

    public const string Speak = "speak";
    public const string Notify = "notify";
    public const string Log = "log";

    public const string Schedule = "schedule";

    public const string Parallel = "parallel";
    public const string Custom = "custom";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        DescribeScreen, ReadScreen, AskLlm, AgentLoop,
        OpenUrl, Search, Navigate, OpenTab, CloseTab, Bookmark,
        ListWindows, FocusWindow, LaunchApp, CloseWindow, WindowState, SwitchApp, Desktop,
        MoveMouse, ClickAt, ClickText, ClickVision, Drag, Hover, Scroll,
        TypeText, PressKey, HotkeySequence, SelectAll, ClearField, Paste, Copy, Cut,
        Media, Volume, Brightness, PlayLocal,
        ClipboardSet, ClipboardGet, File, OpenFile,
        Like, Comment, Share, Follow, Unfollow, Subscribe, SendMessage,
        Wait, WaitForText, WaitForElement, WaitForUrl, If, Loop, ForEachElement, Try, Sequence,
        ExecuteScript, System, Screenshot,
        Speak, Notify, Log, Schedule, Parallel, Custom
    };
}

public sealed class PlanValidationResult
{
    public bool IsValid => Errors.Count == 0;
    public List<string> Errors { get; } = new();
}

public static class PlanValidator
{
    public static PlanValidationResult Validate(ActionPlan? plan)
    {
        var result = new PlanValidationResult();
        if (plan is null)
        {
            result.Errors.Add("Plan is null.");
            return result;
        }

        if (string.IsNullOrWhiteSpace(plan.Intent)) result.Errors.Add("Plan.intent is required.");
        if (plan.Actions is null || plan.Actions.Count == 0) result.Errors.Add("Plan.actions must contain at least one action.");
        else ValidateList(plan.Actions, "actions", result.Errors, 0);
        return result;
    }

    private static void ValidateList(List<PlannedAction>? actions, string path, List<string> errors, int depth)
    {
        if (actions is null) return;
        if (depth > 20)
        {
            errors.Add($"{path}: nesting is too deep.");
            return;
        }

        for (var i = 0; i < actions.Count; i++)
        {
            var action = actions[i];
            var p = $"{path}[{i}]";
            if (action is null)
            {
                errors.Add($"{p} is null.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(action.Type))
            {
                errors.Add($"{p}.type is required.");
                continue;
            }

            if (!ActionTypes.All.Contains(action.Type))
            {
                errors.Add($"{p}.type '{action.Type}' is not a supported primitive.");
                continue;
            }

            if (action.Retry is { MaxAttempts: < 1 }) errors.Add($"{p}.retry.maxAttempts must be >= 1.");
            if (action.Verify is { TimeoutMs: < 0 }) errors.Add($"{p}.verify.timeoutMs must be >= 0.");
            if (action.OnFailMode is not ("abort" or "skip" or "ask_user"))
                errors.Add($"{p}.onFail must be abort, skip or ask_user.");

            ValidateList(action.Actions, $"{p}.actions", errors, depth + 1);
            ValidateList(action.Then, $"{p}.then", errors, depth + 1);
            ValidateList(action.Else, $"{p}.else", errors, depth + 1);
            ValidateList(action.Catch, $"{p}.catch", errors, depth + 1);
            ValidateList(action.Finally, $"{p}.finally", errors, depth + 1);
        }
    }
}
