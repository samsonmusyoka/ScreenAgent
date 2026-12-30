using System.Globalization;
using System.Text.RegularExpressions;
using ScreenAgent.Core.Models;

namespace ScreenAgent.Core.Services;

/// <summary>
/// Deterministic, offline command parser used when no LLM is configured or the LLM reply fails validation.
/// It never refuses a command: anything it cannot map becomes an agent_loop goal.
/// </summary>
public sealed class OfflineCommandParser
{
    private static readonly RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant;

    private static readonly Dictionary<string, string> Sites = new(StringComparer.OrdinalIgnoreCase)
    {
        ["youtube"] = "https://www.youtube.com",
        ["google"] = "https://www.google.com",
        ["gmail"] = "https://mail.google.com",
        ["x"] = "https://x.com",
        ["twitter"] = "https://x.com",
        ["facebook"] = "https://www.facebook.com",
        ["instagram"] = "https://www.instagram.com",
        ["github"] = "https://github.com",
        ["reddit"] = "https://www.reddit.com",
        ["netflix"] = "https://www.netflix.com",
        ["whatsapp web"] = "https://web.whatsapp.com",
        ["chatgpt"] = "https://chatgpt.com",
        ["linkedin"] = "https://www.linkedin.com",
        ["amazon"] = "https://www.amazon.com",
        ["wikipedia"] = "https://www.wikipedia.org",
        ["twitch"] = "https://www.twitch.tv",
        ["spotify web"] = "https://open.spotify.com",
        ["stack overflow"] = "https://stackoverflow.com",
        ["stackoverflow"] = "https://stackoverflow.com"
    };

    private static readonly Dictionary<string, (string Path, string? Process)> Apps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["notepad"] = ("notepad.exe", "notepad"),
        ["calculator"] = ("calc.exe", "CalculatorApp"),
        ["calc"] = ("calc.exe", "CalculatorApp"),
        ["paint"] = ("mspaint.exe", "mspaint"),
        ["cmd"] = ("cmd.exe", "cmd"),
        ["command prompt"] = ("cmd.exe", "cmd"),
        ["powershell"] = ("powershell.exe", "powershell"),
        ["terminal"] = ("wt.exe", "WindowsTerminal"),
        ["windows terminal"] = ("wt.exe", "WindowsTerminal"),
        ["file explorer"] = ("explorer.exe", "explorer"),
        ["explorer"] = ("explorer.exe", "explorer"),
        ["files"] = ("explorer.exe", "explorer"),
        ["settings"] = ("ms-settings:", "SystemSettings"),
        ["windows settings"] = ("ms-settings:", "SystemSettings"),
        ["chrome"] = ("chrome.exe", "chrome"),
        ["google chrome"] = ("chrome.exe", "chrome"),
        ["edge"] = ("msedge.exe", "msedge"),
        ["microsoft edge"] = ("msedge.exe", "msedge"),
        ["firefox"] = ("firefox.exe", "firefox"),
        ["brave"] = ("brave.exe", "brave"),
        ["word"] = ("winword.exe", "WINWORD"),
        ["microsoft word"] = ("winword.exe", "WINWORD"),
        ["excel"] = ("excel.exe", "EXCEL"),
        ["microsoft excel"] = ("excel.exe", "EXCEL"),
        ["powerpoint"] = ("powerpnt.exe", "POWERPNT"),
        ["outlook"] = ("outlook.exe", "OUTLOOK"),
        ["vscode"] = ("code.cmd", "Code"),
        ["vs code"] = ("code.cmd", "Code"),
        ["visual studio code"] = ("code.cmd", "Code"),
        ["spotify"] = ("spotify:", "Spotify"),
        ["whatsapp"] = ("whatsapp:", "WhatsApp"),
        ["telegram"] = ("tg:", "Telegram"),
        ["discord"] = ("discord:", "Discord"),
        ["steam"] = ("steam.exe", "steam"),
        ["task manager"] = ("taskmgr.exe", "Taskmgr"),
        ["control panel"] = ("control.exe", "control"),
        ["snipping tool"] = ("snippingtool.exe", "SnippingTool"),
        ["media player"] = ("wmplayer.exe", "wmplayer"),
        ["vlc"] = ("vlc.exe", "vlc")
    };

    private static readonly HashSet<string> ActionVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "open", "launch", "start", "search", "click", "double", "right", "type", "press", "hit", "scroll", "page",
        "play", "pause", "resume", "next", "previous", "skip", "stop", "set", "change", "turn", "put", "like", "comment",
        "share", "follow", "unfollow", "subscribe", "send", "lock", "sleep", "shutdown", "shut", "restart", "reboot",
        "logoff", "logout", "read", "speak", "say", "summarise", "summarize", "summary", "describe", "take", "capture",
        "wait", "switch", "focus", "activate", "close", "quit", "exit", "minimize", "minimise", "maximize", "maximise",
        "restore", "fullscreen", "mute", "unmute", "volume", "brightness", "dim", "brighten", "run", "execute", "go",
        "visit", "navigate", "copy", "paste", "cut", "select", "clear", "show", "hide", "list", "screenshot", "drag",
        "hover", "move", "refresh", "reload", "back", "forward", "bookmark", "increase", "decrease", "raise", "lower",
        "tile", "alt", "sign", "if", "repeat", "every", "what's", "whats"
    };

    private static readonly Regex CompoundSeparator = new(@"\s+and\s+then\s+|\s+then\s+|;\s*|\s+and\s+", Opt);

    private static readonly Regex ScheduledPrefix = new(@"^(?:in|after)\s+(\d+(?:\.\d+)?)\s*(seconds?|secs?|s|minutes?|mins?|m|hours?|hrs?|h)\b[,\s]*(?:to\s+)?(.+)$", Opt | RegexOptions.Singleline);
    private static readonly Regex ScheduledSuffix = new(@"^(.+?)\s+(?:in|after)\s+(\d+(?:\.\d+)?)\s*(seconds?|secs?|s|minutes?|mins?|m|hours?|hrs?|h)\s*[.!]?$", Opt | RegexOptions.Singleline);
    private static readonly Regex RecurringPrefix = new(@"^every\s+(\d+(?:\.\d+)?)\s*(seconds?|secs?|s|minutes?|mins?|m|hours?|hrs?|h)\b[,\s]*(?:do\s+)?(.+)$", Opt | RegexOptions.Singleline);
    private static readonly Regex AbsolutePrefix = new(@"^(?:at\s+)?(\d{1,2})(?::(\d{2}))?\s*(am|pm)\b[,\s]*(?:do\s+)?(.+)$", Opt | RegexOptions.Singleline);
    private static readonly Regex AbsoluteAt = new(@"^at\s+(\d{1,2}):(\d{2})(?:\s*(am|pm))?\b[,\s]*(?:do\s+)?(.+)$", Opt | RegexOptions.Singleline);

    public ActionPlan Parse(string rawCommand)
    {
        var text = CleanInput(rawCommand);
        if (text.Length == 0) throw new ArgumentException("Command is empty.", nameof(rawCommand));
        var plan = ParseActions(text, 0);
        if (plan.Actions.Count == 0) plan.Actions.Add(AgentLoop(text));
        if (string.IsNullOrWhiteSpace(plan.Intent)) plan.Intent = "offline_plan";
        if (string.IsNullOrWhiteSpace(plan.Explanation)) plan.Explanation = Explain(plan);
        return plan;
    }

    private ActionPlan ParseActions(string raw, int depth)
    {
        var text = CleanInput(raw);
        if (depth > 6 || text.Length == 0) return Fallback(text);

        if (TryScheduling(text, depth, out var scheduled)) return scheduled;
        if (TryConditional(text, depth, out var conditional)) return conditional;
        if (TryRepeat(text, depth, out var repeated)) return repeated;
        if (TryWholeCommand(text, depth, out var whole)) return whole;

        var actions = new List<PlannedAction>();
        var requiresConfirmation = false;
        string? contextEngine = null;
        foreach (var clause in SplitClauses(text))
        {
            var clausePlan = ParseClause(clause, depth, contextEngine);
            if (clausePlan.Actions.Count == 0) continue;
            actions.AddRange(clausePlan.Actions);
            requiresConfirmation |= clausePlan.RequiresConfirmation;
            if (clausePlan.Actions.Count == 1 && clausePlan.Actions[0].Type == ActionTypes.OpenUrl)
                contextEngine = EngineFromUrl(clausePlan.Actions[0].Url);
        }

        if (actions.Count == 0) return Fallback(text);
        return new ActionPlan
        {
            Intent = BuildIntent(actions),
            Actions = actions,
            RequiresConfirmation = requiresConfirmation || actions.Any(SafetyGuard.RequiresForcedConfirmation)
        };
    }

    // ------------------------------------------------------------------ scheduling / compound wrappers

    private bool TryScheduling(string text, int depth, out ActionPlan plan)
    {
        plan = new ActionPlan();
        Match m;
        if ((m = ScheduledPrefix.Match(text)).Success)
        {
            var seconds = ToSeconds(m.Groups[1].Value, m.Groups[2].Value);
            return BuildScheduled(m.Groups[3].Value, new ScheduleSpec { DelaySeconds = seconds }, "scheduled", depth, out plan);
        }

        if ((m = ScheduledSuffix.Match(text)).Success)
        {
            // Do not treat "in 5 minutes" inside a script/type payload as a schedule.
            var body = m.Groups[1].Value.Trim();
            if (body.Length > 0 && !Regex.IsMatch(body, @"^(?:run|execute|type|comment|send)\b", Opt))
            {
                var seconds = ToSeconds(m.Groups[2].Value, m.Groups[3].Value);
                return BuildScheduled(body, new ScheduleSpec { DelaySeconds = seconds }, "scheduled", depth, out plan);
            }
        }

        if ((m = RecurringPrefix.Match(text)).Success)
        {
            var seconds = ToSeconds(m.Groups[1].Value, m.Groups[2].Value);
            return BuildScheduled(m.Groups[3].Value, new ScheduleSpec
            {
                DelaySeconds = seconds,
                Repeat = new RepeatSpec { EverySeconds = seconds }
            }, "recurring", depth, out plan);
        }

        if ((m = AbsoluteAt.Match(text)).Success)
        {
            var hour = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var minute = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            ApplyAmPm(ref hour, m.Groups[3].Value);
            if (hour is >= 0 and <= 23 && minute is >= 0 and <= 59)
            {
                var at = NextOccurrence(hour, minute);
                return BuildScheduled(m.Groups[4].Value, new ScheduleSpec { At = at.ToString("o", CultureInfo.InvariantCulture) }, "scheduled", depth, out plan);
            }
        }

        if ((m = AbsolutePrefix.Match(text)).Success)
        {
            var hour = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var minute = m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
            ApplyAmPm(ref hour, m.Groups[3].Value);
            if (hour is >= 0 and <= 23 && minute is >= 0 and <= 59)
            {
                var at = NextOccurrence(hour, minute);
                return BuildScheduled(m.Groups[4].Value, new ScheduleSpec { At = at.ToString("o", CultureInfo.InvariantCulture) }, "scheduled", depth, out plan);
            }
        }

        return false;
    }

    private bool BuildScheduled(string body, ScheduleSpec schedule, string prefix, int depth, out ActionPlan plan)
    {
        var inner = ParseActions(body, depth + 1);
        inner.Schedule = schedule;
        inner.Intent = prefix + "_" + inner.Intent;
        inner.Explanation = prefix == "recurring"
            ? $"Every {schedule.Repeat?.EverySeconds:0} seconds: {inner.Explanation}"
            : $"Scheduled: {inner.Explanation}";
        plan = inner;
        return inner.Actions.Count > 0;
    }

    private bool TryRepeat(string text, int depth, out ActionPlan plan)
    {
        plan = new ActionPlan();
        var m = Regex.Match(text, @"^repeat\s+(.+?)\s+(\d+)\s+times?$", Opt | RegexOptions.Singleline);
        if (!m.Success) return false;
        var inner = ParseActions(m.Groups[1].Value, depth + 1);
        var count = Math.Clamp(int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), 1, 1000);
        plan = new ActionPlan
        {
            Intent = "repeat_actions",
            Explanation = $"Repeat {inner.Explanation} {count} times.",
            RequiresConfirmation = inner.RequiresConfirmation,
            Actions =
            {
                new PlannedAction
                {
                    Type = ActionTypes.Loop,
                    Count = count,
                    Actions = inner.Actions
                }
            }
        };
        return true;
    }

    private bool TryConditional(string text, int depth, out ActionPlan plan)
    {
        plan = new ActionPlan();
        // if <text> is visible/on screen then <actions> [else <actions>]
        var m = Regex.Match(text,
            @"^if\s+(?:text\s+|element\s+)?[""']?(.+?)[""']?\s+(?:is\s+)?(?:visible|on\s+screen|shown|present)(?:\s+then)?[,\s]+(?:do\s+)?(.+?)(?:\s+else\s+(?:do\s+)?(.+))?$",
            Opt | RegexOptions.Singleline);
        var condition = new ConditionSpec();
        string thenText, elseText;
        if (m.Success)
        {
            condition.TextVisible = m.Groups[1].Value.Trim();
            thenText = m.Groups[2].Value.Trim();
            elseText = m.Groups[3].Success ? m.Groups[3].Value.Trim() : string.Empty;
        }
        else
        {
            var urlMatch = Regex.Match(text, @"^if\s+(?:the\s+)?(?:url|page|website)\s+(?:contains|has|is)\s+[""']?(.+?)[""']?\s+(?:then)?[,\s]+(?:do\s+)?(.+?)(?:\s+else\s+(?:do\s+)?(.+))?$", Opt | RegexOptions.Singleline);
            if (!urlMatch.Success) return false;
            condition.UrlContains = urlMatch.Groups[1].Value.Trim();
            thenText = urlMatch.Groups[2].Value.Trim();
            elseText = urlMatch.Groups[3].Success ? urlMatch.Groups[3].Value.Trim() : string.Empty;
        }

        var thenPlan = ParseActions(thenText, depth + 1);
        var elsePlan = string.IsNullOrWhiteSpace(elseText) ? null : ParseActions(elseText, depth + 1);
        plan = new ActionPlan
        {
            Intent = "conditional_actions",
            Explanation = $"If {condition.TextVisible ?? condition.UrlContains} is present, {thenPlan.Explanation}" +
                          (elsePlan is not null ? $"; otherwise {elsePlan.Explanation}" : string.Empty),
            RequiresConfirmation = thenPlan.RequiresConfirmation || (elsePlan?.RequiresConfirmation ?? false),
            Actions =
            {
                new PlannedAction
                {
                    Type = ActionTypes.If,
                    Condition = condition,
                    Then = thenPlan.Actions,
                    Else = elsePlan?.Actions
                }
            }
        };
        return true;
    }

    // ------------------------------------------------------------------ whole-command handlers (free-form payloads)

    private bool TryWholeCommand(string text, int depth, out ActionPlan plan)
    {
        plan = new ActionPlan();
        if (TryScript(text, out var script)) return Single(plan, script, "execute_script", true);
        if (TrySendMessage(text, out var message)) return Single(plan, message, "send_message");
        if (TryComment(text, out var comment)) return Single(plan, comment, "comment");
        if (TryType(text, out var type)) return Single(plan, type, "type_text");
        if (TrySearchExplicit(text, out var search)) return Single(plan, search, "search");
        if (TryLikeBatch(text, out var likeBatch)) return Single(plan, likeBatch, "like_batch");
        if (TrySummary(text, out var summary)) return Single(plan, summary, "summarize_screen");
        if (TryReadAloud(text, out var read)) return Single(plan, read, "read_screen");
        return false;
    }

    private bool TryScript(string text, out PlannedAction action)
    {
        action = null!;
        var m = Regex.Match(text, @"^(?:run|execute)\s+(?:this\s+|the\s+)?(powershell|cmd|python)(?:\s+script)?\s*[:\-]?\s*(.+)$", Opt | RegexOptions.Singleline);
        if (!m.Success)
        {
            m = Regex.Match(text, @"^(?:run|execute)\s+(?:this\s+)?script\s*[:\-]?\s*(.+)$", Opt | RegexOptions.Singleline);
            if (!m.Success || m.Groups[1].Value.Trim().Length == 0) return false;
            action = new PlannedAction { Type = ActionTypes.ExecuteScript, Language = "powershell", Script = Unquote(m.Groups[1].Value.Trim()), Confirm = true };
            return true;
        }

        action = new PlannedAction
        {
            Type = ActionTypes.ExecuteScript,
            Language = m.Groups[1].Value.ToLowerInvariant(),
            Script = Unquote(m.Groups[2].Value.Trim()),
            Confirm = true
        };
        return action.Script.Length > 0;
    }

    private bool TrySendMessage(string text, out PlannedAction action)
    {
        action = null!;
        var m = Regex.Match(text, @"^send\s+(?:a\s+)?message\s+to\s+(.+?)\s+(?:on|via)\s+(whatsapp|telegram|discord|signal|messenger|slack|teams)\s*(?:saying|that|with(?:\s+text)?|:|-)?\s*(.+)$", Opt | RegexOptions.Singleline);
        if (!m.Success)
        {
            m = Regex.Match(text, @"^send\s+(?:a\s+)?message\s+to\s+(.+?)\s+(?:saying|that|:)\s*(.+)$", Opt | RegexOptions.Singleline);
            if (!m.Success) return false;
            action = new PlannedAction { Type = ActionTypes.SendMessage, App = "whatsapp", Text = Unquote(m.Groups[2].Value.Trim()), Confirm = true };
            SetTo(action, Unquote(m.Groups[1].Value.Trim()));
            return true;
        }

        action = new PlannedAction
        {
            Type = ActionTypes.SendMessage,
            App = m.Groups[2].Value.ToLowerInvariant(),
            Text = Unquote(m.Groups[3].Value.Trim()),
            Confirm = true
        };
        SetTo(action, Unquote(m.Groups[1].Value.Trim()));
        return action.Text.Length > 0;
    }

    private bool TryComment(string text, out PlannedAction action)
    {
        action = null!;
        var m = Regex.Match(text, @"^(?:leave\s+a\s+|post\s+a\s+|write\s+a\s+)?comment(?:\s+on\s+(?:this|the)\s+(?:post|video|tweet|photo|reel))?(?:\s+(?:saying|that|with|:))?[,\s]+(.+)$", Opt | RegexOptions.Singleline);
        if (!m.Success) return false;
        var content = Unquote(m.Groups[1].Value.Trim());
        if (content.Length == 0) return false;
        action = new PlannedAction { Type = ActionTypes.Comment, Text = content, Confirm = true };
        return true;
    }

    private bool TryType(string text, out PlannedAction action)
    {
        action = null!;
        var m = Regex.Match(text, @"^type\s+(?:the\s+text\s+)?(.+)$", Opt | RegexOptions.Singleline);
        if (!m.Success) return false;
        var content = Unquote(m.Groups[1].Value.Trim());
        if (content.Length == 0) return false;
        action = new PlannedAction { Type = ActionTypes.TypeText, Text = content, Into = "focused" };
        return true;
    }

    private bool TrySearchExplicit(string text, out PlannedAction action)
    {
        action = null!;
        var m = Regex.Match(text, @"^search\s+(?:for\s+)?(.+?)\s+(?:on|in)\s+(youtube|google|x|twitter|amazon|bing)$", Opt | RegexOptions.Singleline);
        if (m.Success)
        {
            action = SearchAction(m.Groups[2].Value, m.Groups[1].Value.Trim());
            return true;
        }

        m = Regex.Match(text, @"^(youtube|google|x|twitter|amazon|bing)\s*[:,]?\s+search\s+(?:for\s+)?(.+)$", Opt | RegexOptions.Singleline);
        if (m.Success)
        {
            action = SearchAction(m.Groups[1].Value, m.Groups[2].Value.Trim());
            return true;
        }

        return false;
    }

    private bool TryLikeBatch(string text, out PlannedAction action)
    {
        action = null!;
        var m = Regex.Match(text, @"^like\s+(?:the\s+)?(?:first|next)?\s*(\d+)\s+(?:posts?|tweets?|videos?|items?|photos?|reels?)(?:[,\s]+(?:one\s+|once\s+)?(?:every|each)\s+(\d+(?:\.\d+)?)\s*(seconds?|secs?|s|minutes?|mins?|m))?$", Opt);
        if (!m.Success) return false;
        var max = Math.Clamp(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), 1, 50);
        var inner = new List<PlannedAction> { new() { Type = ActionTypes.Like, Target = "current_post" } };
        if (m.Groups[2].Success)
        {
            var ms = (int)Math.Round(ToSeconds(m.Groups[2].Value, m.Groups[3].Value) * 1000);
            inner.Add(new PlannedAction { Type = ActionTypes.Wait, Ms = Math.Clamp(ms, 0, 3600000) });
        }

        action = new PlannedAction
        {
            Type = ActionTypes.ForEachElement,
            Role = "button",
            Matching = "Like",
            Max = max,
            Actions = inner
        };
        return true;
    }

    private bool TrySummary(string text, out PlannedAction action)
    {
        action = null!;
        if (!Regex.IsMatch(text, @"^(?:summari[sz]e|give\s+me\s+a\s+summary\s+of|summary\s+of)\s+(?:what(?:'s|\s+is)?\s+on\s+)?(?:my\s+|the\s+)?(?:screen|page|display)\??$", Opt)) return false;
        action = new PlannedAction
        {
            Type = ActionTypes.Sequence,
            Actions = new List<PlannedAction>
            {
                new() { Type = ActionTypes.DescribeScreen },
                new() { Type = ActionTypes.AskLlm, Question = "Summarise what is currently visible on this screen in 2-4 clear sentences. Mention the active window and the main content." },
                new() { Type = ActionTypes.Speak, Text = "{{last}}" }
            }
        };
        return true;
    }

    private bool TryReadAloud(string text, out PlannedAction action)
    {
        action = null!;
        if (Regex.IsMatch(text, @"^(?:describe)\s+(?:the\s+)?screen$", Opt))
        {
            action = new PlannedAction { Type = ActionTypes.DescribeScreen };
            return true;
        }

        if (!Regex.IsMatch(text, @"^(?:read|speak|say)\s+(?:me\s+)?(?:the\s+)?(?:screen|page|what(?:'s|\s+is)?\s+on\s+(?:my\s+|the\s+)?screen)(?:\s+(?:aloud|out\s+loud))?$", Opt) &&
            !Regex.IsMatch(text, @"^what(?:'s|\s+is)\s+on\s+(?:my\s+|the\s+)?screen\??$", Opt))
            return false;

        action = new PlannedAction { Type = ActionTypes.ReadScreen, Speak = true };
        return true;
    }

    // ------------------------------------------------------------------ clause parsing

    private ActionPlan ParseClause(string rawClause, int depth, string? defaultEngine)
    {
        var clause = CleanInput(rawClause);
        if (clause.Length == 0) return new ActionPlan();

        // Free-form or whole-clause handlers that should not be split further.
        if (TrySearchExplicit(clause, out var explicitSearch)) return One(explicitSearch, "search");
        if (TrySummary(clause, out var summary)) return One(summary, "summarize_screen");
        if (TryReadAloud(clause, out var read)) return One(read, "read_screen");

        Match m;

        // Scroll to top/bottom/end
        if ((m = Regex.Match(clause, @"^scroll\s+(?:to\s+(?:the\s+)?)?(top|bottom|end|start)(?:\s+of\s+(?:the\s+)?(?:page|screen))?$", Opt)).Success)
        {
            var up = m.Groups[1].Value.Equals("top", StringComparison.OrdinalIgnoreCase) || m.Groups[1].Value.Equals("start", StringComparison.OrdinalIgnoreCase);
            return One(new PlannedAction
            {
                Type = ActionTypes.Scroll,
                Direction = up ? "up" : "down",
                Amount = 800,
                Until = new ScrollUntilSpec { EndOfPage = true, MaxScrolls = 50 }
            }, "scroll_to_" + (up ? "top" : "bottom"));
        }

        if ((m = Regex.Match(clause, @"^(?:page\s+)?scroll\s+(up|down)(?:\s+(?:by\s+)?(\d+)(?:\s*(?:px|pixels))?)?$", Opt)).Success ||
            (m = Regex.Match(clause, @"^page\s+(up|down)$", Opt)).Success)
        {
            var amount = m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 800;
            return One(new PlannedAction { Type = ActionTypes.Scroll, Direction = m.Groups[1].Value.ToLowerInvariant(), Amount = Math.Clamp(amount, 1, 100000) }, "scroll");
        }

        // Volume
        if ((m = Regex.Match(clause, @"^(?:set|change|turn|put)\s+(?:the\s+)?volume\s+(?:to\s+)?(\d{1,3})%?$", Opt)).Success ||
            (m = Regex.Match(clause, @"^volume\s+(?:to\s+)?(\d{1,3})%?$", Opt)).Success)
        {
            return One(new PlannedAction { Type = ActionTypes.Volume, Action = "set", Level = Math.Clamp(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), 0, 100) }, "set_volume");
        }

        if ((m = Regex.Match(clause, @"^(mute|unmute)(?:\s+(?:the\s+)?(?:volume|sound|audio))?$", Opt)).Success)
            return One(new PlannedAction { Type = ActionTypes.Volume, Action = m.Groups[1].Value.ToLowerInvariant() }, "volume_" + m.Groups[1].Value.ToLowerInvariant());
        if ((m = Regex.Match(clause, @"^(?:volume\s+)?(up|down)$", Opt)).Success && clause.StartsWith("volume", StringComparison.OrdinalIgnoreCase))
            return One(new PlannedAction { Type = ActionTypes.Volume, Action = m.Groups[1].Value.ToLowerInvariant() }, "volume_" + m.Groups[1].Value.ToLowerInvariant());
        if (Regex.IsMatch(clause, @"^(?:increase|raise|turn\s+up|bump\s+up)\s+(?:the\s+)?volume$", Opt))
            return One(new PlannedAction { Type = ActionTypes.Volume, Action = "up" }, "volume_up");
        if (Regex.IsMatch(clause, @"^(?:decrease|lower|turn\s+down)\s+(?:the\s+)?volume$", Opt))
            return One(new PlannedAction { Type = ActionTypes.Volume, Action = "down" }, "volume_down");
        if ((m = Regex.Match(clause, @"^(?:set|turn|put)\s+(?:the\s+)?volume\s+(up|down)$", Opt)).Success)
            return One(new PlannedAction { Type = ActionTypes.Volume, Action = m.Groups[1].Value.ToLowerInvariant() }, "volume_" + m.Groups[1].Value.ToLowerInvariant());

        // Brightness
        if ((m = Regex.Match(clause, @"^(?:set|change|turn|put|dim|lower|reduce|brighten)\s+(?:the\s+)?(?:screen\s+|display\s+)?brightness\s+(?:to\s+)?(\d{1,3})%?$", Opt)).Success ||
            (m = Regex.Match(clause, @"^brightness\s+(?:to\s+)?(\d{1,3})%?$", Opt)).Success)
        {
            return One(new PlannedAction { Type = ActionTypes.Brightness, Level = Math.Clamp(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), 0, 100) }, "set_brightness");
        }

        if ((m = Regex.Match(clause, @"^(?:dim|lower)\s+(?:the\s+)?(?:screen|display|brightness)(?:\s+to\s+(\d{1,3})%?)?$", Opt)).Success)
            return One(new PlannedAction { Type = ActionTypes.Brightness, Level = m.Groups[1].Success ? Math.Clamp(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), 0, 100) : 40 }, "dim_screen");
        if ((m = Regex.Match(clause, @"^(?:brighten|brighten\s+up)\s+(?:the\s+)?(?:screen|display)(?:\s+to\s+(\d{1,3})%?)?$", Opt)).Success)
            return One(new PlannedAction { Type = ActionTypes.Brightness, Level = m.Groups[1].Success ? Math.Clamp(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), 0, 100) : 85 }, "brighten_screen");

        // Media transport
        if ((m = Regex.Match(clause, @"^(play|pause|resume|toggle)(?:\s+(?:the\s+)?(?:media|music|video|playback))?$", Opt)).Success)
        {
            var verb = m.Groups[1].Value.ToLowerInvariant();
            var mediaAction = verb == "pause" ? "pause" : verb == "resume" ? "play" : "toggle";
            return One(new PlannedAction { Type = ActionTypes.Media, Action = mediaAction }, "media_" + mediaAction);
        }

        if ((m = Regex.Match(clause, @"^(next|previous|prev|skip)(?:\s+(?:track|song|video|media))?$", Opt)).Success)
        {
            var verb = m.Groups[1].Value.ToLowerInvariant();
            return One(new PlannedAction { Type = ActionTypes.Media, Action = verb is "next" or "skip" ? "next" : "previous" }, "media_next");
        }

        if (Regex.IsMatch(clause, @"^stop\s+(?:the\s+)?(?:media|music|video|playback)$", Opt))
            return One(new PlannedAction { Type = ActionTypes.Media, Action = "stop" }, "media_stop");

        if ((m = Regex.Match(clause, @"^(?:seek|skip)\s+(forward|back|backward)\s+(?:by\s+)?(\d+(?:\.\d+)?)\s*(?:seconds?|secs?|s)?$", Opt)).Success)
        {
            var seconds = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * (m.Groups[1].Value.StartsWith("back", StringComparison.OrdinalIgnoreCase) ? -1 : 1);
            return One(new PlannedAction { Type = ActionTypes.Media, Action = "seek", Seconds = seconds }, "media_seek");
        }

        // Screenshot
        if ((m = Regex.Match(clause, @"^(?:take|capture|grab)\s+(?:a\s+)?screenshot(?:\s+of\s+(?:the\s+)?(current|this|focused)\s+window)?$", Opt)).Success ||
            (m = Regex.Match(clause, @"^screenshot(?:\s+(?:of\s+)?(?:the\s+)?(current|this|focused)\s+window)?$", Opt)).Success)
        {
            var focused = m.Groups.Count > 1 && m.Groups[1].Success;
            return One(new PlannedAction
            {
                Type = ActionTypes.Screenshot,
                Region = focused ? new RegionSpec { Window = "focused" } : null
            }, "screenshot");
        }

        // System power / session
        if (Regex.IsMatch(clause, @"^lock(?:\s+(?:the|my)\s+(?:pc|computer|screen|workstation))?$", Opt))
            return One(new PlannedAction { Type = ActionTypes.System, Action = "lock", Confirm = true }, "system_lock");
        if (Regex.IsMatch(clause, @"^(?:sleep|suspend)(?:\s+(?:the|my)\s+(?:pc|computer))?$", Opt))
            return One(new PlannedAction { Type = ActionTypes.System, Action = "sleep", Confirm = true }, "system_sleep");
        if (Regex.IsMatch(clause, @"^shut\s*down(?:\s+(?:the|my)\s+(?:pc|computer))?$", Opt))
            return One(new PlannedAction { Type = ActionTypes.System, Action = "shutdown", Confirm = true }, "system_shutdown");
        if (Regex.IsMatch(clause, @"^(?:restart|reboot)(?:\s+(?:the|my)\s+(?:pc|computer))?$", Opt))
            return One(new PlannedAction { Type = ActionTypes.System, Action = "restart", Confirm = true }, "system_restart");
        if (Regex.IsMatch(clause, @"^(?:log\s*off|logout|sign\s+out)(?:\s+(?:the|my)\s+(?:pc|computer|windows))?$", Opt))
            return One(new PlannedAction { Type = ActionTypes.System, Action = "logoff", Confirm = true }, "system_logoff");

        // Keyboard / clipboard
        if (Regex.IsMatch(clause, @"^select\s+all$", Opt)) return One(new PlannedAction { Type = ActionTypes.SelectAll }, "select_all");
        if (Regex.IsMatch(clause, @"^(?:clear\s+(?:the\s+)?field|clear\s+input)$", Opt)) return One(new PlannedAction { Type = ActionTypes.ClearField }, "clear_field");
        if (Regex.IsMatch(clause, @"^paste$", Opt)) return One(new PlannedAction { Type = ActionTypes.Paste }, "paste");
        if (Regex.IsMatch(clause, @"^copy$", Opt)) return One(new PlannedAction { Type = ActionTypes.Copy }, "copy");
        if (Regex.IsMatch(clause, @"^cut$", Opt)) return One(new PlannedAction { Type = ActionTypes.Cut }, "cut");

        if ((m = Regex.Match(clause, @"^(?:copy|put)\s+(.+?)\s+to\s+(?:the\s+)?clipboard$", Opt | RegexOptions.Singleline)).Success)
            return One(new PlannedAction { Type = ActionTypes.ClipboardSet, Text = Unquote(m.Groups[1].Value.Trim()) }, "clipboard_set");
        if ((m = Regex.Match(clause, @"^paste\s+[""'](.+)[""']$", Opt | RegexOptions.Singleline)).Success)
        {
            return Multi(new[]
            {
                new PlannedAction { Type = ActionTypes.ClipboardSet, Text = m.Groups[1].Value },
                new PlannedAction { Type = ActionTypes.Paste }
            }, "paste_text");
        }

        if ((m = Regex.Match(clause, @"^(?:press|hit)\s+(?:the\s+)?(.+?)(?:\s+key)?$", Opt)).Success)
        {
            var keys = m.Groups[1].Value.Trim();
            if (keys.Length > 0)
                return One(new PlannedAction { Type = ActionTypes.PressKey, Keys = JsonString(string.Join("+", keys.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(k => k.Equals("win", StringComparison.OrdinalIgnoreCase) ? "WIN" : k))) }, "press_key");
        }

        // Pointer coordinates
        if ((m = Regex.Match(clause, @"^(double\s+click|right\s+click|click)\s+(?:at\s+)?(-?\d+)\s*[, ]\s*(-?\d+)$", Opt)).Success)
        {
            var verb = m.Groups[1].Value.ToLowerInvariant();
            return One(new PlannedAction
            {
                Type = ActionTypes.ClickAt,
                X = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
                Y = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture),
                Button = verb.StartsWith("right") ? "right" : "left",
                Count = verb.StartsWith("double") ? 2 : 1
            }, "click_at");
        }

        if ((m = Regex.Match(clause, @"^click\s+(?:on\s+)?(?:the\s+)?(?:button|link|tab|text)?\s*[""'](.+?)[""'](?:\s+(?:button|link))?$", Opt)).Success)
        {
            return One(new PlannedAction { Type = ActionTypes.ClickText, Text = Unquote(m.Groups[1].Value.Trim()), Role = "any" }, "click_text");
        }

        if ((m = Regex.Match(clause, @"^click\s+(?:on\s+)?(?:the\s+)?(button|link|tab)?\s*(.+)$", Opt)).Success)
        {
            var role = m.Groups[1].Success ? m.Groups[1].Value.ToLowerInvariant() : "any";
            var text = m.Groups[2].Value.Trim();
            text = Regex.Replace(text, @"\s+(?:button|link|tab)$", string.Empty, RegexOptions.IgnoreCase).Trim();
            return One(new PlannedAction { Type = ActionTypes.ClickText, Text = Unquote(text), Role = role }, "click_text");
        }

        if ((m = Regex.Match(clause, @"^drag\s+from\s+(-?\d+)\s*[, ]\s*(-?\d+)\s+to\s+(-?\d+)\s*[, ]\s*(-?\d+)$", Opt)).Success)
        {
            return One(new PlannedAction
            {
                Type = ActionTypes.Drag,
                From = JsonIntArray(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)),
                To = JsonIntArray(int.Parse(m.Groups[3].Value), int.Parse(m.Groups[4].Value)),
                DurationMs = 500,
                Button = "left"
            }, "drag");
        }

        if ((m = Regex.Match(clause, @"^(?:move|hover)(?:\s+(?:the\s+)?mouse)?\s+(?:to\s+|at\s+)?(-?\d+)\s*[, ]\s*(-?\d+)$", Opt)).Success)
        {
            var hover = clause.StartsWith("hover", StringComparison.OrdinalIgnoreCase);
            return One(new PlannedAction
            {
                Type = hover ? ActionTypes.Hover : ActionTypes.MoveMouse,
                X = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture),
                Y = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
                Smooth = true
            }, hover ? "hover" : "move_mouse");
        }

        // Clipboard via type_text handler (whole) is already handled before splitting; keep a clause-level fallback.
        if (TryType(clause, out var typed)) return One(typed, "type_text");

        // Wait
        if ((m = Regex.Match(clause, @"^wait(?:\s+for)?\s+(\d+(?:\.\d+)?)\s*(seconds?|secs?|s|minutes?|mins?|m)$", Opt)).Success)
            return One(new PlannedAction { Type = ActionTypes.Wait, Ms = Math.Clamp((int)Math.Round(ToSeconds(m.Groups[1].Value, m.Groups[2].Value) * 1000), 0, 3600000) }, "wait");
        if ((m = Regex.Match(clause, @"^wait\s+for\s+[""']?(.+?)[""']?(?:\s+to\s+(?:appear|show|load))?$", Opt)).Success)
            return One(new PlannedAction { Type = ActionTypes.WaitForText, Text = m.Groups[1].Value.Trim(), TimeoutMs = 10000 }, "wait_for_text");

        // Navigation
        if (Regex.IsMatch(clause, @"^(?:go\s+back|back)$", Opt)) return One(new PlannedAction { Type = ActionTypes.Navigate, History = "back" }, "navigate_back");
        if (Regex.IsMatch(clause, @"^(?:go\s+forward|forward)$", Opt)) return One(new PlannedAction { Type = ActionTypes.Navigate, History = "forward" }, "navigate_forward");
        if (Regex.IsMatch(clause, @"^(?:reload|refresh)(?:\s+(?:the\s+)?(?:page|tab))?$", Opt)) return One(new PlannedAction { Type = ActionTypes.Navigate, History = "reload" }, "navigate_reload");
        if ((m = Regex.Match(clause, @"^(?:open|new)\s+tab(?:\s+(?:with|at|to|for)?\s*(.+))?$", Opt)).Success)
            return One(new PlannedAction { Type = ActionTypes.OpenTab, Url = m.Groups[1].Success ? NormalizeUrlOrNull(m.Groups[1].Value.Trim()) : null }, "open_tab");
        if (Regex.IsMatch(clause, @"^close\s+(?:the\s+)?(?:current\s+)?tab$", Opt)) return One(new PlannedAction { Type = ActionTypes.CloseTab }, "close_tab");
        if ((m = Regex.Match(clause, @"^bookmark(?:\s+(?:this|the)\s+(?:page|tab))?(?:\s+as\s+(.+))?$", Opt)).Success)
            return One(new PlannedAction { Type = ActionTypes.Bookmark, Add = true, Title = m.Groups[1].Success ? Unquote(m.Groups[1].Value.Trim()) : null }, "bookmark");

        // Windows / apps
        if (Regex.IsMatch(clause, @"^(?:list|show)\s+(?:the\s+)?(?:open\s+)?windows$", Opt))
            return One(new PlannedAction { Type = ActionTypes.ListWindows }, "list_windows");
        if (Regex.IsMatch(clause, @"^(?:switch\s+app|alt\s*tab|next\s+app)$", Opt))
            return One(new PlannedAction { Type = ActionTypes.SwitchApp }, "switch_app");
        if (Regex.IsMatch(clause, @"^(?:show\s+(?:the\s+)?desktop|show\s+desktop)$", Opt) ||
            Regex.IsMatch(clause, @"^(?:minimi[sz]e|hide)\s+(?:everything|all\s+windows)$", Opt))
            return One(new PlannedAction { Type = ActionTypes.Desktop, Action = "show" }, "show_desktop");
        if (Regex.IsMatch(clause, @"^close\s+(?:the\s+)?(?:current|active|this)\s+window$", Opt) || Regex.IsMatch(clause, @"^close\s+window$", Opt))
            return One(new PlannedAction { Type = ActionTypes.PressKey, Keys = JsonString("ALT+F4") }, "close_active_window");

        if ((m = Regex.Match(clause, @"^(?:switch\s+to|focus(?:\s+on)?|activate|bring\s+up)\s+(.+?)(?:\s+(?:app|application|window))?$", Opt)).Success)
        {
            var target = CleanTarget(m.Groups[1].Value);
            return One(SwitchToApp(target), "focus_window");
        }

        if ((m = Regex.Match(clause, @"^tile\s+(.+?)\s+(?:to\s+(?:the\s+)?)?(left|right)$", Opt)).Success)
        {
            var target = CleanTarget(m.Groups[1].Value);
            return One(WindowStateAction("tile_" + m.Groups[2].Value.ToLowerInvariant(), target), "window_state");
        }

        if ((m = Regex.Match(clause, @"^(minimi[sz]e|maximi[sz]e|restore|full\s*screen)\s+(?:the\s+)?(.+?)(?:\s+window)?$", Opt)).Success)
        {
            var verb = m.Groups[1].Value.ToLowerInvariant().Replace(" ", string.Empty);
            var actionName = verb.StartsWith("minim") ? "minimize" : verb.StartsWith("maxim") ? "maximize" : verb == "fullscreen" ? "fullscreen" : "restore";
            var target = CleanTarget(m.Groups[2].Value);
            if (Regex.IsMatch(target, @"^(everything|all|all windows)$", Opt))
                return One(new PlannedAction { Type = ActionTypes.Desktop, Action = "show" }, "show_desktop");
            return One(WindowStateAction(actionName, target), "window_state");
        }

        if ((m = Regex.Match(clause, @"^full\s*screen$", Opt)).Success)
            return One(WindowStateAction("fullscreen", string.Empty), "window_state");

        if ((m = Regex.Match(clause, @"^(?:close|quit|exit)\s+(?:the\s+)?(.+)$", Opt)).Success)
        {
            var target = CleanTarget(m.Groups[1].Value);
            return One(CloseAppAction(target), "close_window");
        }

        // Search (with optional context engine)
        if ((m = Regex.Match(clause, @"^search\s+(?:for\s+)?(.+)$", Opt | RegexOptions.Singleline)).Success)
        {
            var engine = string.IsNullOrWhiteSpace(defaultEngine) ? "google" : defaultEngine!;
            return One(SearchAction(engine, m.Groups[1].Value.Trim()), "search");
        }

        // Media / play
        if (TryPlay(clause, defaultEngine, out var playActions)) return new ActionPlan { Intent = "play_media", Actions = playActions };

        // Social sugar
        if ((m = Regex.Match(clause, @"^(?:like|upvote)\s+(?:this|the\s+(?:current|first))?(?:\s*(post|tweet|video|photo|reel|thread))?$", Opt)).Success ||
            Regex.IsMatch(clause, @"^like\s+this\s*$", Opt))
            return One(new PlannedAction { Type = ActionTypes.Like, Target = "current_post" }, "like");
        if ((m = Regex.Match(clause, @"^unfollow(?:\s+(?:this\s+)?(?:user|account|channel))?$", Opt)).Success)
            return One(new PlannedAction { Type = ActionTypes.Unfollow, Confirm = true }, "unfollow");
        if ((m = Regex.Match(clause, @"^follow(?:\s+(?:this\s+)?(?:user|account|channel))?$", Opt)).Success)
            return One(new PlannedAction { Type = ActionTypes.Follow, Confirm = true }, "follow");
        if ((m = Regex.Match(clause, @"^subscribe(?:\s+(?:to\s+)?(?:this\s+)?(?:channel|user))?$", Opt)).Success)
            return One(new PlannedAction { Type = ActionTypes.Subscribe }, "subscribe");
        if ((m = Regex.Match(clause, @"^share(?:(\s+this)?(?:\s+(?:post|video|tweet|it))?)(?:\s+(?:to|with)\s+(.+))?$", Opt)).Success && Regex.IsMatch(clause, @"^share\b", Opt))
        {
            if (clause.Equals("share", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(clause, @"^share\s+(?:this|it|the\s+(?:post|video|tweet))", Opt))
                return One(new PlannedAction { Type = ActionTypes.Share, To = m.Groups[2].Success ? JsonString(m.Groups[2].Value.Trim()) : null, Confirm = true }, "share");
        }

        // Open app / URL / folder
        if (TryOpen(clause, out var openActions)) return new ActionPlan { Intent = "open_target", Actions = openActions };

        // Never refuse: hand the clause to the agent loop.
        return One(AgentLoop(clause), "agent_loop");
    }

    private bool TryOpen(string clause, out List<PlannedAction> actions)
    {
        actions = new List<PlannedAction>();
        var m = Regex.Match(clause, @"^(?:open|launch|start|visit|browse\s+to|go\s+to)\s+(.+)$", Opt | RegexOptions.Singleline);
        if (!m.Success) return false;
        var target = m.Groups[1].Value.Trim();
        target = Regex.Replace(target, @"^(?:the\s+|my\s+)", string.Empty, RegexOptions.IgnoreCase).Trim();
        target = Regex.Replace(target, @"^(?:url|website|web\s*site|link)\s+", string.Empty, RegexOptions.IgnoreCase).Trim();
        target = Unquote(target);
        if (target.Length == 0) return false;

        var siteKey = target.TrimEnd('/').ToLowerInvariant();
        if (siteKey.StartsWith("www.")) siteKey = siteKey[4..];
        if (Sites.TryGetValue(siteKey, out var site))
        {
            actions.Add(OpenUrlAction(site));
            return true;
        }

        if (LooksLikeUrl(target))
        {
            actions.Add(OpenUrlAction(NormalizeUrl(target)));
            return true;
        }

        var special = TrySpecialFolder(target);
        if (special is not null)
        {
            actions.Add(new PlannedAction { Type = ActionTypes.LaunchApp, Path = "explorer.exe", Args = new List<string> { special }, WaitForWindow = false });
            return true;
        }

        if (TryKnownApp(target, out var path, out _))
        {
            actions.Add(new PlannedAction { Type = ActionTypes.LaunchApp, Path = path, WaitForWindow = IsExecutablePath(path) });
            return true;
        }

        if (LooksLikePath(target))
        {
            actions.Add(new PlannedAction { Type = ActionTypes.LaunchApp, Path = target, WaitForWindow = false });
            return true;
        }

        if (Regex.IsMatch(target, @"^(?:first|next|this|that|current|selected|previous|last)\b", Opt))
            return false;

        // Unknown names still go to launch_app: Windows resolves many App Paths and protocols via ShellExecute.
        actions.Add(new PlannedAction { Type = ActionTypes.LaunchApp, Path = target, WaitForWindow = false });
        return true;
    }

    private bool TryPlay(string clause, string? defaultEngine, out List<PlannedAction> actions)
    {
        actions = new List<PlannedAction>();
        if (!clause.StartsWith("play ", StringComparison.OrdinalIgnoreCase)) return false;

        // Local media file
        var local = Regex.Match(clause, @"^play\s+(?:the\s+)?(?:file\s+|video\s+|song\s+)?[""']?(.+?\.(?:mp4|mkv|avi|mov|webm|mp3|wav|flac|m4a|wmv))[""']?$", Opt);
        if (local.Success && (local.Groups[1].Value.Contains('\\') || local.Groups[1].Value.Contains('/') || local.Groups[1].Value.Contains(':')))
        {
            actions.Add(new PlannedAction { Type = ActionTypes.PlayLocal, Path = local.Groups[1].Value.Trim() });
            return true;
        }

        var liked = Regex.Match(clause, @"^play\s+(?:my\s+)?liked\s+songs(?:\s+on\s+spotify)?$", Opt);
        if (liked.Success)
        {
            actions.Add(new PlannedAction { Type = ActionTypes.LaunchApp, Path = "spotify:", WaitForWindow = false });
            actions.Add(new PlannedAction { Type = ActionTypes.Wait, Ms = 1500 });
            actions.Add(AgentLoop("open Liked Songs in Spotify and press play", "music_playing"));
            return true;
        }

        var onApp = Regex.Match(clause, @"^play\s+(?:some\s+|the\s+)?(.+?)\s+(?:on|in|using)\s+(youtube|spotify|netflix|soundcloud|vlc)$", Opt);
        if (onApp.Success)
        {
            var query = onApp.Groups[1].Value.Trim();
            var app = onApp.Groups[2].Value.ToLowerInvariant();
            AddPlayOnApp(actions, app, query);
            return true;
        }

        // Context: "open youtube and play lofi" -> search YouTube for lofi and start the first video.
        if (string.Equals(defaultEngine, "youtube", StringComparison.OrdinalIgnoreCase))
        {
            var query = clause[5..].Trim();
            AddPlayOnApp(actions, "youtube", query);
            return true;
        }

        var queryOnly = clause[5..].Trim();
        if (queryOnly.Length == 0) return false;
        actions.Add(AgentLoop($"play {queryOnly} and make sure it is playing", "media_playing"));
        return true;
    }

    private static void AddPlayOnApp(List<PlannedAction> actions, string app, string query)
    {
        switch (app)
        {
            case "youtube":
                actions.Add(SearchAction("youtube", query));
                actions.Add(new PlannedAction { Type = ActionTypes.Wait, Ms = 1500 });
                actions.Add(AgentLoop($"play the first video result for \"{query}\" and make sure it is playing", "video_playing"));
                break;
            case "spotify":
                actions.Add(new PlannedAction { Type = ActionTypes.LaunchApp, Path = "spotify:", WaitForWindow = false });
                actions.Add(new PlannedAction { Type = ActionTypes.Wait, Ms = 1500 });
                actions.Add(AgentLoop($"play {query} on Spotify and make sure it is playing", "music_playing"));
                break;
            default:
                actions.Add(AgentLoop($"play {query} on {app} and make sure it is playing", "media_playing"));
                break;
        }
    }

    // ------------------------------------------------------------------ helpers

    private static ActionPlan Fallback(string text) => new()
    {
        Intent = "agent_loop",
        Explanation = text.Length == 0 ? "No command." : $"Use the agent loop to: {text}",
        Actions = { AgentLoop(text) }
    };

    private static bool Single(ActionPlan plan, PlannedAction action, string intent, bool? forceConfirm = null)
    {
        plan.Intent = intent;
        plan.Actions = new List<PlannedAction> { action };
        plan.RequiresConfirmation = forceConfirm == true || SafetyGuard.RequiresForcedConfirmation(action);
        return true;
    }

    private static ActionPlan One(PlannedAction action, string intent) => new()
    {
        Intent = intent,
        Actions = new List<PlannedAction> { action },
        RequiresConfirmation = SafetyGuard.RequiresForcedConfirmation(action)
    };

    private static ActionPlan Multi(IEnumerable<PlannedAction> actions, string intent)
    {
        var list = actions.ToList();
        return new ActionPlan { Intent = intent, Actions = list, RequiresConfirmation = list.Any(SafetyGuard.RequiresForcedConfirmation) };
    }

    private static PlannedAction AgentLoop(string goal, string? stopWhen = null) => new()
    {
        Type = ActionTypes.AgentLoop,
        Goal = goal,
        MaxSteps = 12,
        StopWhen = stopWhen
    };

    private static PlannedAction SearchAction(string engine, string query) => new()
    {
        Type = ActionTypes.Search,
        Engine = engine.Trim().ToLowerInvariant() switch { "twitter" => "x", "youtube" => "youtube", "google" => "google", "amazon" => "amazon", "bing" => "bing", "x" => "x", var other => other },
        Query = query.Trim()
    };

    private static PlannedAction OpenUrlAction(string url) => new() { Type = ActionTypes.OpenUrl, Url = NormalizeUrl(url) };

    private static PlannedAction SwitchToApp(string target)
    {
        if (TryKnownApp(target, out var path, out var process))
        {
            var focus = new PlannedAction { Type = ActionTypes.FocusWindow, Process = process, TitleContains = null };
            var launch = new PlannedAction { Type = ActionTypes.LaunchApp, Path = path, WaitForWindow = IsExecutablePath(path) };
            return new PlannedAction { Type = ActionTypes.Try, Actions = new List<PlannedAction> { focus }, Catch = new List<PlannedAction> { launch } };
        }

        return new PlannedAction
        {
            Type = ActionTypes.Try,
            Actions = new List<PlannedAction> { new() { Type = ActionTypes.FocusWindow, TitleContains = target } },
            Catch = new List<PlannedAction> { new() { Type = ActionTypes.LaunchApp, Path = target, WaitForWindow = false } }
        };
    }

    private static PlannedAction WindowStateAction(string action, string target) => new()
    {
        Type = ActionTypes.WindowState,
        Action = action,
        TitleContains = target.Length == 0 ? null : target,
        Process = target.Length > 0 && TryKnownApp(target, out _, out var proc) ? proc : null
    };

    private static PlannedAction CloseAppAction(string target) => new()
    {
        Type = ActionTypes.CloseWindow,
        TitleContains = TryKnownApp(target, out _, out _) ? null : target,
        Process = TryKnownApp(target, out _, out var proc) ? proc : null
    };

    private static bool TryKnownApp(string target, out string path, out string? process)
    {
        path = string.Empty;
        process = null;
        var normalized = Regex.Replace(target.Trim().TrimEnd('.'), @"\s+", " ");
        if (Apps.TryGetValue(normalized, out var app))
        {
            path = app.Path;
            process = app.Process;
            return true;
        }

        if (normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !normalized.Contains('\\') && !normalized.Contains('/'))
        {
            path = normalized;
            process = Path.GetFileNameWithoutExtension(normalized);
            return true;
        }

        return false;
    }

    private static string? TrySpecialFolder(string target)
    {
        var key = target.ToLowerInvariant();
        return key switch
        {
            "documents" or "my documents" or "document folder" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "downloads" or "download folder" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            "desktop" or "my desktop" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "pictures" or "my pictures" => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "music" or "my music" => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            "videos" or "my videos" => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            _ => null
        };
    }

    private static string CleanTarget(string raw)
    {
        var target = raw.Trim().TrimEnd('.', '!', '?');
        target = Regex.Replace(target, @"^(?:the|my)\s+", string.Empty, RegexOptions.IgnoreCase).Trim();
        return target;
    }

    private static bool LooksLikeUrl(string target)
    {
        if (Regex.IsMatch(target, @"^https?://\S+$", Opt)) return true;
        if (target.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && !target.Contains(' ')) return true;
        return Regex.IsMatch(target, @"^[\w-]+(?:\.[\w-]+)*\.(?:com|org|net|io|dev|ai|co|edu|gov|uk|ke|tv|me|app|gg)(?:/\S*)?$", Opt) && !target.Contains(' ');
    }

    private static bool LooksLikePath(string target) =>
        target.Contains('\\') || target.StartsWith("/", StringComparison.Ordinal) || Regex.IsMatch(target, @"^[A-Za-z]:", Opt);

    private static bool IsExecutablePath(string path) =>
        !path.EndsWith(":", StringComparison.Ordinal) && !path.Contains("://") && !path.Equals("ms-settings:", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeUrl(string url)
    {
        url = url.Trim();
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return url;
        return "https://" + url.TrimStart('/');
    }

    private static string? NormalizeUrlOrNull(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        raw = raw.Trim();
        if (raw.Contains(' ')) return null;
        if (raw.StartsWith("http", StringComparison.OrdinalIgnoreCase) || raw.Contains('.')) return NormalizeUrl(raw);
        return null;
    }

    private static string? EngineFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var u = url.ToLowerInvariant();
        if (u.Contains("youtube.com") || u.Contains("youtu.be")) return "youtube";
        if (u.Contains("google.com")) return "google";
        if (u.Contains("x.com") || u.Contains("twitter.com")) return "x";
        if (u.Contains("amazon.")) return "amazon";
        if (u.Contains("bing.com")) return "bing";
        return null;
    }

    private static List<string> SplitClauses(string text)
    {
        var result = new List<string>();
        var last = 0;
        foreach (Match match in CompoundSeparator.Matches(text))
        {
            if (match.Index < last) continue;
            var after = text[(match.Index + match.Length)..].TrimStart();
            if (!StartsAction(after)) continue;
            var segment = text[last..match.Index].Trim().Trim(',', ';', ' ');
            if (segment.Length > 0) result.Add(segment);
            last = match.Index + match.Length;
        }

        var tail = text[last..].Trim().Trim(',', ';', ' ');
        if (tail.Length > 0) result.Add(tail);
        if (result.Count == 0) result.Add(text);
        return result;
    }

    private static bool StartsAction(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var first = text.Split(new[] { ' ', '\t', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        first = first.Trim('"', '\'', ',', ';', ':').ToLowerInvariant();
        return ActionVerbs.Contains(first);
    }

    private static string CleanInput(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var text = raw.Trim();
        text = text.Replace("’", "'").Replace("‘", "'");
        text = Regex.Replace(text, @"\s+", " ");
        // Only strip a single trailing sentence period when it is not part of a URL, path, or version.
        if (text.EndsWith(".", StringComparison.Ordinal) && !text.EndsWith("..", StringComparison.Ordinal) &&
            !Regex.IsMatch(text, @"(?:\.\w{1,5}|:\\?[^ ]*|/\S*)\.$"))
            text = text[..^1];
        return text.Trim();
    }

    private static string Unquote(string value)
    {
        value = value.Trim();
        if (value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
            value = value[1..^1];
        return value.Trim();
    }

    private static double ToSeconds(string number, string unit)
    {
        var value = double.Parse(number, CultureInfo.InvariantCulture);
        var u = unit.ToLowerInvariant();
        if (u.StartsWith("h")) return value * 3600;
        if (u.StartsWith("m")) return value * 60;
        return value;
    }

    private static void ApplyAmPm(ref int hour, string marker)
    {
        if (string.IsNullOrWhiteSpace(marker)) return;
        var pm = marker.Equals("pm", StringComparison.OrdinalIgnoreCase);
        if (pm && hour < 12) hour += 12;
        if (!pm && hour == 12) hour = 0;
    }

    private static DateTimeOffset NextOccurrence(int hour, int minute)
    {
        var now = DateTimeOffset.Now;
        var candidate = new DateTimeOffset(now.Year, now.Month, now.Day, hour, minute, 0, now.Offset);
        if (candidate <= now) candidate = candidate.AddDays(1);
        return candidate;
    }

    private static string BuildIntent(List<PlannedAction> actions)
    {
        var parts = actions.Take(3).Select(a => a.Type).Distinct().ToList();
        return parts.Count > 0 ? string.Join("_", parts) : "offline_plan";
    }

    private static string Explain(ActionPlan plan)
    {
        if (plan.Actions.Count == 0) return "No actions.";
        var parts = new List<string>();
        foreach (var a in plan.Actions.Take(4))
        {
            parts.Add(a.Type switch
            {
                ActionTypes.OpenUrl => $"open {a.Url}",
                ActionTypes.Search => $"search {a.Engine} for \"{a.Query}\"",
                ActionTypes.LaunchApp => $"launch {a.Path}",
                ActionTypes.FocusWindow => $"focus {a.Process ?? a.TitleContains}",
                ActionTypes.ClickText => $"click \"{a.Text}\"",
                ActionTypes.TypeText => $"type {a.Text?.Length ?? 0} characters",
                ActionTypes.PressKey => "press a key",
                ActionTypes.Wait => $"wait {a.Ms} ms",
                ActionTypes.Speak => "speak the result",
                ActionTypes.AgentLoop => $"agent loop: {a.Goal}",
                ActionTypes.ExecuteScript => $"run a {a.Language} script",
                ActionTypes.System => $"system {a.Action}",
                ActionTypes.ReadScreen => "read the screen",
                ActionTypes.Screenshot => "take a screenshot",
                ActionTypes.Volume => $"volume {a.Action}",
                ActionTypes.Brightness => $"set brightness to {a.Level}",
                _ => a.Type.Replace('_', ' ')
            });
        }

        var text = string.Join(", then ", parts);
        if (plan.Actions.Count > 4) text += ", …";
        return char.ToUpperInvariant(text[0]) + text[1..] + ".";
    }

    private static System.Text.Json.JsonElement JsonString(string value) =>
        System.Text.Json.JsonSerializer.SerializeToElement(value);

    private static System.Text.Json.JsonElement JsonIntArray(params int[] values) =>
        System.Text.Json.JsonSerializer.SerializeToElement(values);

    private static void SetTo(PlannedAction action, string value) => action.To = JsonString(value);
}
