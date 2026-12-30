using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ScreenAgent.Core.Abstractions;
using ScreenAgent.Core.Models;

namespace ScreenAgent.Core.Services;

/// <summary>
/// Perceive -> plan -> act -> verify loop used by the agent_loop primitive. Hard-capped by maxSteps and always
/// routed through the IActionRunner so SafetyGuard confirmations and rate limits still apply to each inner action.
/// </summary>
public sealed class AgentLoopEngine
{
    public const int HardStepCap = 25;
    private readonly IActionRunner _runner;
    private readonly ILlmClient _llm;
    private readonly IScreenStateProvider _screens;
    private readonly SafetyGuard _safety;
    private readonly SettingsService _settings;
    private readonly LogService _log;

    public AgentLoopEngine(IActionRunner runner, ILlmClient llm, IScreenStateProvider screens, SafetyGuard safety, SettingsService settings, LogService log)
    {
        _runner = runner;
        _llm = llm;
        _screens = screens;
        _safety = safety;
        _settings = settings;
        _log = log;
    }

    public async Task<AgentLoopResult> RunAsync(string goal, int? maxSteps, string? stopWhen, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(goal)) throw new ArgumentException("agent_loop requires a goal.", nameof(goal));
        goal = goal.Trim();
        var configuredCap = Math.Clamp(_settings.Current.AgentLoopMaxSteps, 1, HardStepCap);
        var requested = maxSteps ?? configuredCap;
        var cap = Math.Clamp(requested, 1, configuredCap);

        if (!_llm.IsConfigured)
        {
            _log.Info($"Agent loop running in offline heuristic mode (LLM not configured): {goal}", "agent");
            return await RunOfflineHeuristicAsync(goal, stopWhen, cap, ct).ConfigureAwait(false);
        }

        var trace = new List<AgentLoopStep>();
        var lastError = string.Empty;
        var invalidResponses = 0;

        for (var step = 1; step <= cap; step++)
        {
            ct.ThrowIfCancellationRequested();
            _safety.ThrowIfKilled();

            var state = await CaptureStateAsync(ct).ConfigureAwait(false);
            if (IsStopConditionMet(stopWhen, state))
            {
                return new AgentLoopResult { Success = true, Done = true, Steps = step - 1, Trace = trace, Message = $"Stop condition '{stopWhen}' reached." };
            }

            string reply;
            try
            {
                reply = await _llm.CompleteAsync(PromptLibrary.AgentLoopSystemPrompt, BuildStepPrompt(goal, step, cap, stopWhen, state, trace), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested || _safety.IsKilled)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = "LLM call failed: " + ex.Message;
                _log.Warn($"Agent loop step {step}: {lastError}", "agent");
                if (trace.Count == 0)
                    return await RunOfflineHeuristicAsync(goal, stopWhen, cap, ct).ConfigureAwait(false);
                break;
            }

            var decision = ParseDecision(reply);
            if (decision is null)
            {
                invalidResponses++;
                lastError = "LLM returned invalid agent-loop JSON.";
                trace.Add(new AgentLoopStep { Step = step, Thought = "(invalid response)", Result = lastError });
                _log.Warn($"Agent loop step {step}: {lastError}", "agent");
                if (invalidResponses >= 2) break;
                continue;
            }
            invalidResponses = 0;

            if (decision.Done || decision.Action is null)
            {
                trace.Add(new AgentLoopStep { Step = step, Thought = decision.Thought, Done = true, Result = "Goal reported complete." });
                return new AgentLoopResult { Success = true, Done = true, Steps = step - 1, Trace = trace, Message = decision.Thought.Length > 0 ? decision.Thought : "Goal complete." };
            }

            var action = decision.Action;
            if (string.IsNullOrWhiteSpace(action.Type) || !ActionTypes.All.Contains(action.Type))
            {
                lastError = $"Unsupported action type '{action.Type}'.";
                trace.Add(new AgentLoopStep { Step = step, Thought = decision.Thought, Action = action, Result = lastError });
                _log.Warn($"Agent loop step {step}: {lastError}", "agent");
                continue;
            }

            if (string.Equals(action.Type, ActionTypes.AgentLoop, StringComparison.OrdinalIgnoreCase))
            {
                lastError = "Nested agent_loop actions are not allowed.";
                trace.Add(new AgentLoopStep { Step = step, Thought = decision.Thought, Action = action, Result = lastError });
                continue;
            }

            ct.ThrowIfCancellationRequested();
            _safety.ThrowIfKilled();
            ActionOutcome outcome;
            try
            {
                outcome = await _runner.ExecuteSingleAsync(action, "agent_loop", ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested || _safety.IsKilled)
            {
                throw;
            }
            catch (Exception ex)
            {
                outcome = ActionOutcome.Fail(ex.Message);
            }

            var resultText = outcome.Success
                ? (outcome.Skipped ? "skipped: " + (outcome.Output ?? string.Empty) : "ok" + (string.IsNullOrWhiteSpace(outcome.Output) ? string.Empty : ": " + Excerpt(outcome.Output, 180)))
                : "failed: " + outcome.Error;
            trace.Add(new AgentLoopStep { Step = step, Thought = decision.Thought, Action = action, Result = resultText });
            _log.Info($"Agent loop step {step}/{cap}: {action.Type} -> {resultText}", "agent");

            if (!outcome.Success)
            {
                lastError = outcome.Error ?? "Action failed.";
                continue;
            }

            lastError = string.Empty;
            // Check the stop condition right away so we do not spend an extra LLM call when it is observable.
            if (!string.IsNullOrWhiteSpace(stopWhen))
            {
                var after = await CaptureStateAsync(CancellationToken.None).ConfigureAwait(false);
                if (IsStopConditionMet(stopWhen, after))
                    return new AgentLoopResult { Success = true, Done = true, Steps = step, Trace = trace, Message = $"Stop condition '{stopWhen}' reached." };
            }
        }

        ct.ThrowIfCancellationRequested();
        _safety.ThrowIfKilled();
        return new AgentLoopResult
        {
            Success = false,
            Done = false,
            Steps = trace.Count,
            Trace = trace,
            Message = string.IsNullOrWhiteSpace(lastError)
                ? $"Agent loop stopped after {Math.Min(cap, Math.Max(1, trace.Count))} step(s) without finishing."
                : $"Agent loop stopped: {lastError}"
        };
    }

    private async Task<AgentLoopResult> RunOfflineHeuristicAsync(string goal, string? stopWhen, int cap, CancellationToken ct)
    {
        var trace = new List<AgentLoopStep>();
        var state = await CaptureStateAsync(ct).ConfigureAwait(false);
        if (IsStopConditionMet(stopWhen, state))
            return new AgentLoopResult { Success = true, Done = true, Steps = 0, Trace = trace, Message = "Stop condition already met." };

        var lowerGoal = goal.ToLowerInvariant();
        var tokens = Tokenize(goal);
        var candidate = FindBestCandidate(state, tokens, lowerGoal);

        PlannedAction? action = null;
        string thought;
        if (candidate is not null)
        {
            action = new PlannedAction { Type = ActionTypes.ClickText, Text = candidate.Name, Role = candidate.Type.ToLowerInvariant() };
            thought = $"Offline heuristic: click the best matching element \"{candidate.Name}\".";
        }
        else if (lowerGoal.Contains("like"))
        {
            action = new PlannedAction { Type = ActionTypes.Like, Target = "current_post" };
            thought = "Offline heuristic: trigger the Like action.";
        }
        else if (lowerGoal.Contains("play") || lowerGoal.Contains("pause") || lowerGoal.Contains("resume"))
        {
            action = new PlannedAction { Type = ActionTypes.Media, Action = lowerGoal.Contains("pause") ? "pause" : "toggle" };
            thought = "Offline heuristic: send the media play/pause key.";
        }
        else if (lowerGoal.Contains("scroll"))
        {
            action = new PlannedAction { Type = ActionTypes.Scroll, Direction = "down", Amount = 800 };
            thought = "Offline heuristic: scroll down.";
        }
        else
        {
            action = new PlannedAction { Type = ActionTypes.PressKey, Keys = JsonSerializer.SerializeToElement("ENTER") };
            thought = "Offline heuristic: press Enter on the current selection.";
        }

        var outcome = await _runner.ExecuteSingleAsync(action, "agent_loop", ct).ConfigureAwait(false);
        trace.Add(new AgentLoopStep
        {
            Step = 1,
            Thought = thought,
            Action = action,
            Result = outcome.Success ? "ok" : "failed: " + outcome.Error,
            Done = outcome.Success
        });

        if (!outcome.Success)
        {
            return new AgentLoopResult { Success = false, Done = false, Steps = 1, Trace = trace, Message = "Offline agent loop failed: " + outcome.Error };
        }

        return new AgentLoopResult
        {
            Success = true,
            Done = true,
            Steps = 1,
            Trace = trace,
            Message = "Completed with the offline heuristic. Configure an LLM for full multi-step reasoning."
        };
    }

    private static InteractiveElement? FindBestCandidate(ScreenState state, List<string> tokens, string lowerGoal)
    {
        var elements = state.InteractiveElements
            .Where(e => e.IsEnabled && !string.IsNullOrWhiteSpace(e.Name) && e.Bounds.Width > 2 && e.Bounds.Height > 2)
            .Where(e => e.Type is "Button" or "Hyperlink" or "ListItem" or "MenuItem" or "TabItem" or "CheckBox" or "RadioButton" or "Image" or "Custom")
            .ToList();
        if (elements.Count == 0) return null;

        if (lowerGoal.Contains("liked songs"))
        {
            var liked = elements.FirstOrDefault(e => e.Name.Contains("Liked Songs", StringComparison.OrdinalIgnoreCase));
            if (liked is not null) return liked;
        }

        var stopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "play", "open", "press", "click", "first", "next", "result", "video", "make", "sure", "that", "this", "with",
            "then", "from", "into", "current", "screen", "page", "and", "the", "for", "please", "start", "open", "spotify",
            "youtube", "song", "music", "watch", "paused", "playing", "liked", "songs"
        };

        InteractiveElement? best = null;
        var bestScore = 0;
        foreach (var element in elements)
        {
            var name = element.Name;
            var score = 0;
            if (lowerGoal.Contains(name.ToLowerInvariant()) && name.Length >= 3) score += 6;
            foreach (var token in tokens)
            {
                if (token.Length < 3 || stopWords.Contains(token)) continue;
                if (name.Contains(token, StringComparison.OrdinalIgnoreCase)) score += 3;
            }

            if (element.Type.Equals("Button", StringComparison.OrdinalIgnoreCase)) score += 1;
            if (score > bestScore)
            {
                bestScore = score;
                best = element;
            }
        }

        return bestScore >= 3 ? best : null;
    }

    private static List<string> Tokenize(string goal) =>
        Regex.Matches(goal.ToLowerInvariant(), @"[a-z0-9']+").Select(m => m.Value).Where(t => t.Length >= 2).Distinct().ToList();

    private static bool IsStopConditionMet(string? stopWhen, ScreenState state)
    {
        if (string.IsNullOrWhiteSpace(stopWhen)) return false;
        var spec = stopWhen.Trim().ToLowerInvariant();
        if (spec.StartsWith("url_contains:")) return state.Url.Contains(stopWhen.Trim()[("url_contains:".Length)..].Trim(), StringComparison.OrdinalIgnoreCase);
        if (spec.StartsWith("text_visible:")) return state.AllText.Contains(stopWhen.Trim()[("text_visible:".Length)..].Trim(), StringComparison.OrdinalIgnoreCase);
        if (spec.StartsWith("window_title:")) return state.ActiveWindow.Title.Contains(stopWhen.Trim()[("window_title:".Length)..].Trim(), StringComparison.OrdinalIgnoreCase);
        // Symbolic stop conditions such as video_playing are left to the LLM's own judgement on the next step.
        return false;
    }

    private async Task<ScreenState> CaptureStateAsync(CancellationToken ct)
    {
        try
        {
            return await _screens.GetFreshStateAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Warn("Agent loop capture failed: " + ex.Message, "agent");
            return _screens.CachedState ?? new ScreenState();
        }
    }

    private static string BuildStepPrompt(string goal, int step, int cap, string? stopWhen, ScreenState state, List<AgentLoopStep> trace)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"GOAL: {goal}");
        sb.AppendLine($"STEP: {step} of {cap}");
        sb.AppendLine($"STOP WHEN: {(string.IsNullOrWhiteSpace(stopWhen) ? "the goal is visibly achieved" : stopWhen)}");
        sb.AppendLine();
        sb.AppendLine("CURRENT SCREEN:");
        sb.AppendLine(state.ToPromptText(4500));
        sb.AppendLine();
        if (trace.Count > 0)
        {
            sb.AppendLine("PREVIOUS STEPS:");
            foreach (var t in trace.TakeLast(8))
            {
                var target = t.Action is null ? string.Empty : $" {t.Action.Type} {t.Action.Text ?? t.Action.Url ?? t.Action.Goal ?? t.Action.X + "," + t.Action.Y}".Trim();
                sb.AppendLine($"- step {t.Step}:{target} => {t.Result ?? "(no result)"}");
            }
            sb.AppendLine();
        }

        sb.AppendLine("Return the next single action as JSON, or {\"thought\":\"...\",\"done\":true,\"action\":null} if the goal is complete.");
        return sb.ToString();
    }

    private static AgentDecision? ParseDecision(string reply)
    {
        var json = ActionJson.ExtractJsonObject(reply);
        if (json is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var decision = new AgentDecision
            {
                Thought = root.TryGetProperty("thought", out var th) && th.ValueKind == JsonValueKind.String ? th.GetString() ?? string.Empty : string.Empty,
                Done = root.TryGetProperty("done", out var done) && done.ValueKind == JsonValueKind.True
            };
            if (root.TryGetProperty("action", out var actionElement) && actionElement.ValueKind == JsonValueKind.Object)
                decision.Action = actionElement.Deserialize<PlannedAction>(ActionJson.Options);
            else if (root.TryGetProperty("action", out actionElement) && actionElement.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(actionElement.GetString()))
                decision.Action = ActionJson.DeserializeAction(ActionJson.ExtractJsonObject(actionElement.GetString()) ?? "{}");
            return decision;
        }
        catch
        {
            return null;
        }
    }

    private static string Excerpt(string? text, int max)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var single = string.Join(" ", text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return single.Length <= max ? single : single[..max] + "…";
    }

    private sealed class AgentDecision
    {
        [JsonPropertyName("thought")] public string Thought { get; set; } = string.Empty;
        [JsonPropertyName("done")] public bool Done { get; set; }
        [JsonPropertyName("action")] public PlannedAction? Action { get; set; }
    }
}
