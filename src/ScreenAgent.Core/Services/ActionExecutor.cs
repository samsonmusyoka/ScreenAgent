using System.Diagnostics;
using System.Text.Json;
using ScreenAgent.Core.Abstractions;
using ScreenAgent.Core.Models;

namespace ScreenAgent.Core.Services;

public sealed class ExecutionOptions
{
    public bool? DryRun { get; set; }
    public string Source { get; set; } = "user";
    public bool AllowAgentLoop { get; set; } = true;
    public int MaxDepth { get; set; } = 16;
}

/// <summary>
/// General-purpose desktop automation engine. Executes typed ActionPlans with confirmation gates, rate limiting,
/// dry-run planning, retries, verification and structured logging for every action.
/// </summary>
public sealed partial class ActionExecutor : IActionRunner
{
    private readonly SettingsService _settings;
    private readonly SafetyGuard _safety;
    private readonly IScreenStateProvider _screens;
    private readonly InputService _input;
    private readonly WindowService _windows;
    private readonly ISpeechService _speech;
    private readonly ILlmClient _llm;
    private readonly LogService _log;
    private readonly IUserInteraction _user;
    private AgentLoopEngine? _agentLoop;
    private IScheduler? _scheduler;

    public event Action<string, string>? NotificationRequested;

    public ActionExecutor(
        SettingsService settings,
        SafetyGuard safety,
        IScreenStateProvider screens,
        InputService input,
        WindowService windows,
        ISpeechService speech,
        ILlmClient llm,
        LogService log,
        IUserInteraction userInteraction)
    {
        _settings = settings;
        _safety = safety;
        _screens = screens;
        _input = input;
        _windows = windows;
        _speech = speech;
        _llm = llm;
        _log = log;
        _user = userInteraction;
    }

    public void AttachAgentLoop(AgentLoopEngine agentLoop) => _agentLoop = agentLoop;
    public void AttachScheduler(IScheduler scheduler) => _scheduler = scheduler;

    public async Task<PlanExecutionResult> ExecutePlanAsync(ActionPlan plan, ExecutionOptions? options = null, CancellationToken ct = default)
    {
        options ??= new ExecutionOptions();
        var dryRun = options.DryRun ?? _settings.Current.DryRun;
        var stopwatch = Stopwatch.StartNew();
        var linked = _safety.CreateLinkedTokenSource(ct);
        var context = new ExecutionContext(plan, options, linked.Token, dryRun);
        var result = new PlanExecutionResult();

        try
        {
            _safety.ThrowIfKilled();
            ct.ThrowIfCancellationRequested();
            AddLog(context, new LogEntry
            {
                Level = dryRun ? LogLevels.DryRun : LogLevels.Info,
                Category = "executor",
                Message = $"{(dryRun ? "[dry-run] " : string.Empty)}Plan: {plan.Explanation} ({plan.Actions.Count} top-level action(s))"
            });

            // A plan-level confirmation is an extra gate. Hard-forced actions are still confirmed individually below,
            // so when a plan contains one we let the per-action gate handle it instead of prompting twice.
            var planHasForcedAction = SafetyGuard.PlanRequiresForcedConfirmation(plan);
            var planNeedsConfirm = !planHasForcedAction &&
                                   (plan.RequiresConfirmation || (_settings.Current.RequireConfirmation && PlanHasSideEffects(plan.Actions)));
            if (!dryRun && planNeedsConfirm)
            {
                var forced = SafetyGuard.PlanRequiresForcedConfirmation(plan);
                var approved = await _user.ConfirmAsync(new ConfirmationRequest
                {
                    Title = forced ? "Confirm sensitive plan" : "Confirm plan",
                    Message = $"Run this plan?\n\n{plan.Explanation}\n\nActions: {plan.Actions.Count}",
                    ActionJson = Truncate(ActionJson.Serialize(plan), 6000),
                    Forced = forced
                }, linked.Token).ConfigureAwait(false);

                if (!approved)
                {
                    AddLog(context, new LogEntry { Level = LogLevels.Warn, Category = "executor", Message = "Plan cancelled: confirmation was denied." });
                    result.Success = false;
                    result.Message = "Plan cancelled by the user.";
                    result.Entries = context.Entries.ToList();
                    result.Duration = stopwatch.Elapsed;
                    return result;
                }
            }

            var aborted = false;
            foreach (var action in plan.Actions)
            {
                linked.Token.ThrowIfCancellationRequested();
                _safety.ThrowIfKilled();
                var outcome = await ExecuteWithPolicyAsync(action, context, 0).ConfigureAwait(false);
                if (outcome.Output is not null) context.LastResult = outcome.Output;
                if (outcome.Success) result.ActionsExecuted += outcome.Skipped ? 0 : 1;
                if (!outcome.Success)
                {
                    result.ActionsFailed++;
                    result.Success = false;
                    result.Message = outcome.Error ?? "Action failed.";
                    aborted = true;
                    break;
                }
            }

            if (!aborted)
            {
                result.Success = true;
                result.Message = dryRun ? "Dry-run complete: nothing was executed." : $"Plan complete: {result.ActionsExecuted} action(s) executed.";
            }
            result.Output = context.LastResult;
        }
        catch (OperationCanceledException)
        {
            var killed = _safety.IsKilled;
            result.Success = false;
            result.Cancelled = true;
            result.Message = killed ? "Kill switch activated: plan aborted." : "Plan cancelled.";
            AddLog(context, new LogEntry
            {
                Level = killed ? LogLevels.Warn : LogLevels.Info,
                Category = "executor",
                Message = result.Message
            });
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Message = "Executor error: " + ex.Message;
            AddLog(context, new LogEntry { Level = LogLevels.Error, Category = "executor", Message = result.Message });
        }
        finally
        {
            linked.Dispose();
        }

        result.Entries = context.Entries.ToList();
        result.Duration = stopwatch.Elapsed;
        return result;
    }

    public async Task<ActionOutcome> ExecuteSingleAsync(PlannedAction action, string source = "agent_loop", CancellationToken ct = default)
    {
        var plan = new ActionPlan { Intent = "single_action", Explanation = $"{source}: {action.Type}" };
        var options = new ExecutionOptions { Source = source, AllowAgentLoop = false, DryRun = false };
        var linked = _safety.CreateLinkedTokenSource(ct);
        var context = new ExecutionContext(plan, options, linked.Token, dryRun: false);
        try
        {
            _safety.ThrowIfKilled();
            ct.ThrowIfCancellationRequested();
            var outcome = await ExecuteWithPolicyAsync(action, context, 0).ConfigureAwait(false);
            if (outcome.Output is not null) context.LastResult = outcome.Output;
            return outcome;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ActionOutcome.Fail(ex.Message);
        }
        finally
        {
            linked.Dispose();
        }
    }

    private async Task<ActionOutcome> ExecuteWithPolicyAsync(PlannedAction? action, ExecutionContext ctx, int depth)
    {
        if (action is null) return ActionOutcome.Fail("Null action.");
        if (depth > ctx.Options.MaxDepth) return ActionOutcome.Fail($"Maximum nesting depth ({ctx.Options.MaxDepth}) exceeded at '{action.Type}'.");
        ctx.Token.ThrowIfCancellationRequested();
        _safety.ThrowIfKilled();

        var type = (action.Type ?? string.Empty).Trim().ToLowerInvariant();
        if (!ActionTypes.All.Contains(type))
            return LogFailure(ctx, action, $"Unknown action type '{action.Type}'.", stopwatchMs: 0, abortPlan: true);

        // Dry-run: log the fully traversed plan subtree without touching the desktop, rate limiter or confirmation dialogs.
        if (ctx.IsDryRun)
        {
            DryRunTraverse(action, ctx, depth);
            return ActionOutcome.Ok("dry-run");
        }

        // Hard-coded confirmation gate for sensitive/forced actions. The user can only add gates in Settings, never remove these.
        if (SafetyGuard.IsHardForcedAction(action))
        {
            var reason = SafetyGuard.IsHardForcedAction(action) && action.Confirm == true
                ? "This action is marked confirm:true and requires explicit approval."
                : "This action belongs to a sensitive category and always requires explicit approval.";
            var approved = await _user.ConfirmAsync(new ConfirmationRequest
            {
                Title = "Confirm sensitive action",
                Message = $"{reason}\n\nAction: {DescribeAction(action)}",
                ActionJson = Truncate(ActionJson.Serialize(action, false), 5000),
                Forced = true
            }, ctx.Token).ConfigureAwait(false);
            if (!approved)
            {
                return LogFailure(ctx, action, "User denied confirmation.", 0, abortPlan: true, observedState: null);
            }
        }

        // Rate limiting is hard-coded and applies to executed leaf primitives.
        if (!IsFlowContainer(action))
        {
            var decision = _safety.TryAcquire(WithResolvedText(action, ctx));
            if (!decision.Allowed)
            {
                return LogFailure(ctx, action, decision.Reason ?? "Rate limit exceeded.", 0, abortPlan: true);
            }
        }

        var stopwatch = Stopwatch.StartNew();
        var maxAttempts = Math.Clamp(action.Retry?.MaxAttempts ?? 1, 1, 5);
        var backoffMs = Math.Clamp(action.Retry?.BackoffMs ?? 500, 0, 30000);
        ActionOutcome outcome = ActionOutcome.Fail("Action did not run.");

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            ctx.Token.ThrowIfCancellationRequested();
            _safety.ThrowIfKilled();
            outcome = await ExecuteCoreAsync(action, ctx, depth).ConfigureAwait(false);
            if (outcome.Output is not null) ctx.LastResult = outcome.Output;

            if (outcome.Success && action.Verify is not null)
            {
                var verified = await VerifyAsync(action.Verify, ctx.Token).ConfigureAwait(false);
                if (!verified.ok)
                {
                    outcome = ActionOutcome.Fail("Verification failed: " + verified.reason);
                }
            }

            if (outcome.Success) break;
            if (outcome.AbortPlan) break;
            if (attempt < maxAttempts)
            {
                AddLog(ctx, new LogEntry
                {
                    Level = LogLevels.Warn,
                    Category = "executor",
                    Message = $"Retrying {action.Type} ({attempt + 1}/{maxAttempts}) after: {outcome.Error}",
                    ActionType = action.Type
                });
                if (backoffMs > 0) await Task.Delay(Math.Min(backoffMs * attempt, 30000), ctx.Token).ConfigureAwait(false);
            }
        }

        if (!outcome.Success)
        {
            var mode = action.OnFailMode;
            if (outcome.AbortPlan || mode == "abort")
            {
                LogFailure(ctx, action, outcome.Error ?? "Action failed.", stopwatch.ElapsedMilliseconds, abortPlan: outcome.AbortPlan);
                outcome.AbortPlan = true;
                return outcome;
            }

            if (mode == "skip")
            {
                LogActionEntry(ctx, action, success: false, error: outcome.Error ?? "Action failed (skipped).", stopwatch.ElapsedMilliseconds, "skipped");
                AddLog(ctx, new LogEntry { Level = LogLevels.Warn, Category = "executor", Message = $"Skipping failed {action.Type}: {outcome.Error}", ActionType = action.Type });
                return ActionOutcome.Skip(outcome.Error);
            }

            // ask_user: pause and present a retry / skip / abort choice.
            var choice = await _user.AskUserAsync(new UserPromptRequest
            {
                Title = "Action failed",
                Message = $"Action: {DescribeAction(action)}\nError: {outcome.Error}",
                SuggestionRetry = "Retry the action once",
                SuggestionSkip = "Skip this action and continue the plan"
            }, ctx.Token).ConfigureAwait(false);

            if (choice == UserPromptChoice.Retry)
            {
                ctx.Token.ThrowIfCancellationRequested();
                outcome = await ExecuteCoreAsync(action, ctx, depth).ConfigureAwait(false);
                if (outcome.Success && action.Verify is not null)
                {
                    var verified = await VerifyAsync(action.Verify, ctx.Token).ConfigureAwait(false);
                    if (!verified.ok) outcome = ActionOutcome.Fail("Verification failed: " + verified.reason);
                }

                if (outcome.Success)
                {
                    LogActionEntry(ctx, action, true, null, stopwatch.ElapsedMilliseconds, outcome.Output);
                    return outcome;
                }
            }

            if (choice == UserPromptChoice.Skip)
            {
                LogActionEntry(ctx, action, success: false, error: outcome.Error ?? "Action failed (skipped after user prompt).", stopwatch.ElapsedMilliseconds, "skipped");
                return ActionOutcome.Skip(outcome.Error);
            }

            LogFailure(ctx, action, outcome.Error ?? "Action failed.", stopwatch.ElapsedMilliseconds, abortPlan: true);
            outcome.AbortPlan = true;
            return outcome;
        }

        LogActionEntry(ctx, action, true, null, stopwatch.ElapsedMilliseconds, outcome.Output);
        return outcome;
    }

    private async Task<ActionOutcome> ExecuteCoreAsync(PlannedAction action, ExecutionContext ctx, int depth)
    {
        try
        {
            return await ExecutePrimitiveAsync(action, ctx, depth).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ActionOutcome.Fail(ex.Message);
        }
    }

    private async Task<(bool ok, string reason)> VerifyAsync(VerifySpec verify, CancellationToken ct)
    {
        var timeout = Math.Clamp(verify.TimeoutMs <= 0 ? 8000 : verify.TimeoutMs, 1, 120000);
        var deadline = DateTime.UtcNow.AddMilliseconds(timeout);
        string lastReason = "verification conditions not observed";
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            _safety.ThrowIfKilled();
            var state = await TryGetStateAsync(ct).ConfigureAwait(false);
            if (state is not null && MatchesVerify(verify, state, out lastReason)) return (true, "ok");
            if (DateTime.UtcNow >= deadline) break;
            await Task.Delay(450, ct).ConfigureAwait(false);
        }

        return (false, lastReason);
    }

    private static bool MatchesVerify(VerifySpec verify, ScreenState state, out string reason)
    {
        reason = string.Empty;
        var text = state.AllText;
        if (!string.IsNullOrWhiteSpace(verify.TextVisible) && !text.Contains(verify.TextVisible, StringComparison.OrdinalIgnoreCase))
        {
            reason = $"text '{verify.TextVisible}' is not visible";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(verify.UrlContains) && !state.Url.Contains(verify.UrlContains, StringComparison.OrdinalIgnoreCase))
        {
            reason = $"URL does not contain '{verify.UrlContains}' (current: '{state.Url}')";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(verify.ElementPresent) && !state.InteractiveElements.Any(e => e.Name.Contains(verify.ElementPresent, StringComparison.OrdinalIgnoreCase)))
        {
            reason = $"element '{verify.ElementPresent}' is not present";
            return false;
        }

        return true;
    }

    private async Task<ScreenState?> TryGetStateAsync(CancellationToken ct, RegionSpec? region = null)
    {
        try
        {
            return await _screens.GetFreshStateAsync(ct, region).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || _safety.IsKilled)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Warn("State capture failed during execution: " + ex.Message, "capture");
            return _screens.CachedState;
        }
    }

    private void DryRunTraverse(PlannedAction action, ExecutionContext ctx, int depth)
    {
        if (depth > ctx.Options.MaxDepth + 2) return;
        var forced = SafetyGuard.IsHardForcedAction(action);
        var suffix = forced ? " (would require confirmation)" : string.Empty;
        var entry = new LogEntry
        {
            Level = LogLevels.DryRun,
            Category = "action",
            ActionType = action.Type,
            Success = true,
            ObservedState = null,
            DurationMs = 0,
            Message = $"[dry-run] would run {DescribeAction(action)}{suffix}"
        };
        AddLog(ctx, entry);
        foreach (var child in SafetyGuard.EnumerateChildren(action))
            DryRunTraverse(child, ctx, depth + 1);
    }

    private ActionOutcome LogFailure(ExecutionContext ctx, PlannedAction action, string error, long stopwatchMs, bool abortPlan, string? observedState = null)
    {
        LogActionEntry(ctx, action, success: false, error: error, stopwatchMs, observedState);
        return new ActionOutcome { Success = false, Error = error, AbortPlan = abortPlan };
    }

    private void LogActionEntry(ExecutionContext ctx, PlannedAction action, bool success, string? error, long stopwatchMs, string? output)
    {
        var entry = new LogEntry
        {
            Level = LogLevels.Action,
            Category = "action",
            ActionType = action.Type,
            Success = success,
            Error = error,
            ObservedState = ObservedStateJson(),
            DurationMs = stopwatchMs,
            Message = $"{DescribeAction(action)} -> {(success ? "success" : "FAILED")}{(string.IsNullOrWhiteSpace(error) ? string.Empty : ": " + error)}"
        };
        AddLog(ctx, entry);
    }

    private void AddLog(ExecutionContext ctx, LogEntry entry)
    {
        if (entry.TimestampUtc == default) entry.TimestampUtc = DateTimeOffset.UtcNow;
        ctx.AddEntry(entry);
        _log.Write(entry);
    }

    private void AddLog(ExecutionContext ctx, string level, string message, string category = "executor")
    {
        AddLog(ctx, new LogEntry { Level = level, Category = category, Message = message });
    }

    private string? ObservedStateJson()
    {
        try
        {
            var state = _screens.CachedState;
            if (state is null) return null;
            return JsonSerializer.Serialize(new
            {
                window = state.ActiveWindow.Title,
                process = state.ActiveWindow.Process,
                url = state.Url,
                text = Excerpt(state.VisibleText, 220)
            }, ActionJson.Options);
        }
        catch
        {
            return null;
        }
    }

    private static string DescribeAction(PlannedAction action)
    {
        var type = action.Type;
        return type switch
        {
            ActionTypes.OpenUrl => $"open_url {action.Url}",
            ActionTypes.Search => $"search {action.Engine} for \"{action.Query}\"",
            ActionTypes.LaunchApp => $"launch_app {action.Path}",
            ActionTypes.FocusWindow => $"focus_window {action.Process ?? action.TitleContains}",
            ActionTypes.ClickText => $"click_text \"{action.Text}\"",
            ActionTypes.ClickAt => $"click_at ({action.X},{action.Y})",
            ActionTypes.ClickVision => $"click_vision \"{action.Description}\"",
            ActionTypes.TypeText => $"type_text ({action.Text?.Length ?? 0} chars)",
            ActionTypes.PressKey => $"press_key {KeysToString(action.Keys)}",
            ActionTypes.AgentLoop => $"agent_loop \"{action.Goal}\" (max {action.MaxSteps ?? 12} steps)",
            ActionTypes.ExecuteScript => $"execute_script ({action.Language}, {action.Script?.Length ?? 0} chars)",
            ActionTypes.Speak => "speak",
            ActionTypes.Wait => $"wait {action.Ms ?? 0} ms",
            ActionTypes.System => $"system {action.Action}",
            ActionTypes.Screenshot => "screenshot",
            ActionTypes.Volume => $"volume {action.Action} {action.Level?.ToString() ?? string.Empty}".Trim(),
            ActionTypes.Brightness => $"brightness {action.Level}",
            ActionTypes.Media => $"media {action.Action}",
            ActionTypes.File => $"file {action.Op} {action.Path}",
            _ => type + (action.Id is null ? string.Empty : $" [{action.Id}]")
        };
    }

    private static string KeysToString(JsonElement? keys)
    {
        if (keys is null) return string.Empty;
        var k = keys.Value;
        if (k.ValueKind == JsonValueKind.String) return k.GetString() ?? string.Empty;
        if (k.ValueKind == JsonValueKind.Array) return string.Join("+", k.EnumerateArray().Select(e => e.ToString()));
        return k.ToString();
    }

    private static string Excerpt(string? value, int max)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var single = string.Join(" ", value.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return single.Length <= max ? single : single[..max] + "…";
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max] + "…";

    private static bool IsFlowContainer(PlannedAction action)
    {
        var type = action.Type?.ToLowerInvariant();
        return type is ActionTypes.Sequence or ActionTypes.Parallel or ActionTypes.If or ActionTypes.Loop
            or ActionTypes.ForEachElement or ActionTypes.Try or ActionTypes.Schedule;
    }

    private static bool PlanHasSideEffects(List<PlannedAction> actions) => actions.Any(HasSideEffect);

    private static bool HasSideEffect(PlannedAction action) => HasSideEffect(action, 0);

    private static bool HasSideEffect(PlannedAction action, int depth)
    {
        if (depth > 20) return true;
        var type = action.Type?.ToLowerInvariant();
        var children = SafetyGuard.EnumerateChildren(action).ToList();
        switch (type)
        {
            case ActionTypes.DescribeScreen:
            case ActionTypes.ReadScreen:
            case ActionTypes.AskLlm:
            case ActionTypes.ListWindows:
            case ActionTypes.ClipboardGet:
            case ActionTypes.Speak:
            case ActionTypes.Notify:
            case ActionTypes.Log:
            case ActionTypes.Wait:
            case ActionTypes.WaitForText:
            case ActionTypes.WaitForElement:
            case ActionTypes.WaitForUrl:
            case ActionTypes.Screenshot:
                return false;
            case ActionTypes.Sequence:
            case ActionTypes.Parallel:
            case ActionTypes.If:
            case ActionTypes.Loop:
            case ActionTypes.ForEachElement:
            case ActionTypes.Try:
            case ActionTypes.Schedule:
            case ActionTypes.Custom:
                return children.Count == 0 || children.Any(c => HasSideEffect(c, depth + 1));
            default:
                return true;
        }
    }

    /// <summary>Builds a shallow copy with the resolved text so rate limits count template-expanded characters.</summary>
    private static PlannedAction WithResolvedText(PlannedAction action, ExecutionContext ctx)
    {
        var type = action.Type?.ToLowerInvariant();
        if (type is not (ActionTypes.TypeText or ActionTypes.Comment or ActionTypes.SendMessage)) return action;
        if (string.IsNullOrEmpty(action.Text) || !action.Text.Contains("{{", StringComparison.Ordinal)) return action;
        return new PlannedAction
        {
            Type = action.Type ?? string.Empty,
            Text = ctx.Resolve(action.Text),
            Confirm = action.Confirm,
            Id = action.Id
        };
    }

    internal sealed class ExecutionContext
    {
        private readonly object _entryGate = new();
        public ActionPlan Plan { get; }
        public ExecutionOptions Options { get; }
        public CancellationToken Token { get; }
        public bool IsDryRun { get; }
        public List<LogEntry> Entries { get; } = new();
        public InteractiveElement? CurrentElement { get; set; }
        public string? LastResult { get; set; }
        public string Source => Options.Source;

        public ExecutionContext(ActionPlan plan, ExecutionOptions options, CancellationToken token, bool dryRun)
        {
            Plan = plan;
            Options = options;
            Token = token;
            IsDryRun = dryRun;
        }

        public void AddEntry(LogEntry entry)
        {
            lock (_entryGate) Entries.Add(entry);
        }

        public string Resolve(string? text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.Replace("{{last}}", LastResult ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }
    }
}
