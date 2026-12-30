using System.Text;
using ScreenAgent.Core.Abstractions;
using ScreenAgent.Core.Models;

namespace ScreenAgent.Core.Services;

/// <summary>
/// Turns vague natural-language commands into a validated ActionPlan. Uses the configured LLM when available and
/// falls back to the deterministic offline parser whenever the LLM is absent, unreachable, or returns invalid JSON.
/// </summary>
public sealed class CommandEnhancer
{
    private readonly ILlmClient _llm;
    private readonly IScreenStateProvider _screens;
    private readonly LogService _log;
    private readonly OfflineCommandParser _offline;

    public CommandEnhancer(ILlmClient llm, IScreenStateProvider screens, LogService log, OfflineCommandParser? offline = null)
    {
        _llm = llm;
        _screens = screens;
        _log = log;
        _offline = offline ?? new OfflineCommandParser();
    }

    public async Task<ActionPlan> EnhanceAsync(string rawCommand, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawCommand)) throw new ArgumentException("Command is empty.", nameof(rawCommand));
        var command = rawCommand.Trim();

        if (_llm.IsConfigured)
        {
            try
            {
                var prompt = await BuildUserPromptAsync(command, ct).ConfigureAwait(false);
                var reply = await _llm.CompleteAsync(PromptLibrary.CommandEnhancerSystemPrompt, prompt, ct).ConfigureAwait(false);
                var json = ActionJson.ExtractJsonObject(reply);
                if (json is null)
                {
                    _log.Warn("LLM enhancer returned no JSON object; using offline parser.", "enhancer");
                }
                else
                {
                    ActionPlan? plan;
                    try { plan = ActionJson.DeserializePlan(json); }
                    catch (Exception ex)
                    {
                        _log.Warn("LLM enhancer returned invalid JSON (" + ex.Message + "); using offline parser.", "enhancer");
                        plan = null;
                    }

                    if (plan is not null)
                    {
                        Normalize(plan);
                        var validation = PlanValidator.Validate(plan);
                        if (validation.IsValid)
                        {
                            _log.Info($"Enhanced command with {_llm.GetType().Name}: {plan.Explanation}", "enhancer");
                            return plan;
                        }

                        _log.Warn("LLM plan failed validation: " + string.Join(" ", validation.Errors.Take(4)), "enhancer");
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.Warn("LLM enhancement failed (" + ex.Message + "); using offline parser.", "enhancer");
            }
        }

        var offline = _offline.Parse(command);
        Normalize(offline);
        _log.Info($"Enhanced command offline: {offline.Explanation}", "enhancer");
        return offline;
    }

    private static void Normalize(ActionPlan plan)
    {
        plan.Actions ??= new List<PlannedAction>();
        if (string.IsNullOrWhiteSpace(plan.Intent)) plan.Intent = "llm_plan";
        if (string.IsNullOrWhiteSpace(plan.Explanation)) plan.Explanation = plan.Intent.Replace('_', ' ');
        if (plan.Schedule is not null)
        {
            if (plan.Schedule.DelaySeconds is < 0) plan.Schedule.DelaySeconds = 0;
            if (plan.Schedule.Repeat is { EverySeconds: <= 0 }) plan.Schedule.Repeat = null;
            var hasTiming = plan.Schedule.DelaySeconds is > 0 || !string.IsNullOrWhiteSpace(plan.Schedule.At) || plan.Schedule.Repeat is not null;
            if (!hasTiming) plan.Schedule = null;
        }

        // Forced-confirmation categories must be reflected at plan level too; SafetyGuard still re-checks at runtime.
        if (SafetyGuard.PlanRequiresForcedConfirmation(plan)) plan.RequiresConfirmation = true;
    }

    private async Task<string> BuildUserPromptAsync(string command, CancellationToken ct)
    {
        var sb = new StringBuilder();
        sb.AppendLine("USER COMMAND:");
        sb.AppendLine(command);
        sb.AppendLine();
        sb.AppendLine($"CURRENT LOCAL TIME: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} (UTC {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss}Z)");
        sb.AppendLine();

        ScreenState? state = _screens.CachedState;
        if (state is null)
        {
            try { state = await _screens.GetFreshStateAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { _log.Warn("Enhancer could not capture the screen: " + ex.Message, "enhancer"); }
        }

        sb.AppendLine("CURRENT SCREEN STATE:");
        sb.AppendLine(state is null ? "(screen state unavailable)" : state.ToPromptText(5000));
        sb.AppendLine();

        var history = _screens.GetRecentHistory(TimeSpan.FromSeconds(30));
        if (history.Count > 1)
        {
            sb.AppendLine("SCREEN HISTORY (last 30 seconds, most recent last):");
            foreach (var past in history.TakeLast(4))
            {
                sb.AppendLine($"- {past.CapturedAtUtc.ToLocalTime():HH:mm:ss} window=\"{past.ActiveWindow.Title}\" url=\"{past.Url}\" text=\"{Excerpt(past.VisibleText, 160)}\"");
            }
            sb.AppendLine();
        }

        sb.AppendLine("Produce the JSON plan now. Use only primitives from the schema. If the command is scheduled, put timing in the top-level schedule and keep only the executable actions in actions.");
        return sb.ToString();
    }

    private static string Excerpt(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var single = string.Join(" ", text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return single.Length <= max ? single : single[..max] + "…";
    }
}
