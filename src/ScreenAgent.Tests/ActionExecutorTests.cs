using System.Diagnostics;
using ScreenAgent.Core.Models;
using ScreenAgent.Core.Services;

namespace ScreenAgent.Tests;

public class ActionExecutorTests
{
    private static string EscapePowerShellLiteral(string value) => value.Replace("'", "''");

    [Fact]
    public async Task DryRun_TraversesNestedForcedActions_LogsAndExecutesNothing()
    {
        using var h = new TestHarness(s => s.DryRun = true);
        var marker = Path.Combine(h.Root, "must-not-exist.txt");
        var script = $"Set-Content -LiteralPath '{EscapePowerShellLiteral(marker)}' -Value 'executed'";
        var plan = new ActionPlan
        {
            Intent = "dry_run_plan",
            Explanation = "Dry run nested forced actions",
            RequiresConfirmation = true,
            Actions =
            {
                new PlannedAction
                {
                    Type = ActionTypes.Sequence,
                    Actions = new List<PlannedAction>
                    {
                        new PlannedAction { Type = ActionTypes.ClickAt, X = 500, Y = 500 },
                        new PlannedAction { Type = ActionTypes.ExecuteScript, Language = "powershell", Script = script }
                    }
                }
            }
        };

        var result = await h.Executor.ExecutePlanAsync(plan);

        Assert.True(result.Success);
        Assert.Contains("Dry-run", result.Message);
        Assert.Equal(0, h.User.ConfirmCalls);
        Assert.Equal(0, h.User.AskCalls);
        Assert.False(File.Exists(marker));
        Assert.Empty(h.Speech.Spoken);

        var dryEntries = result.Entries.Where(e => e.Level == LogLevels.DryRun).ToList();
        Assert.Contains(dryEntries, e => e.ActionType == ActionTypes.Sequence);
        Assert.Contains(dryEntries, e => e.ActionType == ActionTypes.ClickAt);
        Assert.Contains(dryEntries, e => e.ActionType == ActionTypes.ExecuteScript && e.Message.Contains("would require confirmation", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(result.Entries, e => e.Level == LogLevels.Action);
        Assert.Contains("[dry-run]", h.LogText);
    }

    [Fact]
    public async Task ForcedAction_DeniedConfirmation_AbortsPlanWithoutExecutingScriptOrLaterActions()
    {
        using var h = new TestHarness(s => s.RequireConfirmation = false, user: new FakeUserInteraction { ConfirmResult = false });
        var marker = Path.Combine(h.Root, "script-must-not-run.txt");
        var script = $"Set-Content -LiteralPath '{EscapePowerShellLiteral(marker)}' -Value 'executed'";
        var plan = new ActionPlan
        {
            Intent = "forced_script",
            Explanation = "Run a script (denied)",
            Actions =
            {
                new PlannedAction { Type = ActionTypes.ExecuteScript, Language = "powershell", Script = script },
                new PlannedAction { Type = ActionTypes.Speak, Text = "should not run" }
            }
        };

        var result = await h.Executor.ExecutePlanAsync(plan);

        Assert.False(result.Success);
        Assert.Equal(1, h.User.ConfirmCalls);
        Assert.NotNull(h.User.LastConfirmation);
        Assert.True(h.User.LastConfirmation!.Forced);
        Assert.Contains("always requires explicit approval", h.User.LastConfirmation.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("denied", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(marker));
        Assert.Empty(h.Speech.Spoken);
        var failedEntry = Assert.Single(result.Entries, e => e.Level == LogLevels.Action && e.ActionType == ActionTypes.ExecuteScript);
        Assert.False(failedEntry.Success);
        Assert.Contains("denied", failedEntry.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ForcedAction_ConfirmTrue_IsAlsoGatedWhenRequireConfirmationSettingIsFalse()
    {
        using var h = new TestHarness(s => s.RequireConfirmation = false, user: new FakeUserInteraction { ConfirmResult = false });
        var plan = new ActionPlan
        {
            Intent = "confirm_true",
            Explanation = "A click marked confirm:true",
            Actions = { new PlannedAction { Type = ActionTypes.ClickText, Text = "Delete everything", Confirm = true } }
        };

        var result = await h.Executor.ExecutePlanAsync(plan);

        Assert.False(result.Success);
        Assert.Equal(1, h.User.ConfirmCalls);
        Assert.True(h.User.LastConfirmation!.Forced);
        Assert.Contains("confirm:true", h.User.LastConfirmation.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, result.ActionsExecuted);
    }

    [Fact]
    public async Task PlanLevelConfirmation_Denied_StopsBeforeAnySideEffect()
    {
        using var h = new TestHarness(user: new FakeUserInteraction { ConfirmResult = false });
        Assert.True(h.Settings.Current.RequireConfirmation);
        var plan = new ActionPlan
        {
            Intent = "open_site",
            Explanation = "Open example.com and speak",
            Actions =
            {
                new PlannedAction { Type = ActionTypes.OpenUrl, Url = "https://example.invalid/" },
                new PlannedAction { Type = ActionTypes.Speak, Text = "after" }
            }
        };

        var result = await h.Executor.ExecutePlanAsync(plan);

        Assert.False(result.Success);
        Assert.Equal(1, h.User.ConfirmCalls);
        Assert.False(h.User.LastConfirmation!.Forced);
        Assert.Contains("cancelled", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, result.ActionsExecuted);
        Assert.Empty(h.Speech.Spoken);
    }

    [Fact]
    public async Task LogSpeakWait_ExecuteSuccessfully_AndEveryActionLogsObservedState()
    {
        using var h = new TestHarness(s => s.RequireConfirmation = false);
        var plan = new ActionPlan
        {
            Intent = "feedback",
            Explanation = "Log, speak and wait",
            Actions =
            {
                new PlannedAction { Type = ActionTypes.Log, Text = "hello from the plan" },
                new PlannedAction { Type = ActionTypes.Speak, Text = "spoken text" },
                new PlannedAction { Type = ActionTypes.Wait, Ms = 0 }
            }
        };

        var result = await h.Executor.ExecutePlanAsync(plan);

        Assert.True(result.Success, result.Message);
        Assert.Equal(3, result.ActionsExecuted);
        Assert.Equal(0, result.ActionsFailed);
        Assert.Equal(new[] { "spoken text" }, h.Speech.Spoken);

        var actionEntries = result.Entries.Where(e => e.Level == LogLevels.Action).ToList();
        Assert.Equal(3, actionEntries.Count);
        Assert.All(actionEntries, e =>
        {
            Assert.True(e.Success);
            Assert.False(string.IsNullOrWhiteSpace(e.ObservedState));
            Assert.Contains("Test Window", e.ObservedState!, StringComparison.Ordinal);
            Assert.NotNull(e.DurationMs);
        });
        Assert.Contains(actionEntries, e => e.ActionType == ActionTypes.Speak);
        Assert.Contains("hello from the plan", h.LogText);
    }

    [Fact]
    public async Task FailedPrimitive_RetriesThenSkips_WhenOnFailIsSkip()
    {
        using var h = new TestHarness(s => s.RequireConfirmation = false);
        var plan = new ActionPlan
        {
            Intent = "retry_and_skip",
            Explanation = "Click a missing element with retries and skip on failure",
            Actions =
            {
                new PlannedAction
                {
                    Type = ActionTypes.ClickText,
                    Text = "Absent Button",
                    Role = "button",
                    Retry = new RetrySpec { MaxAttempts = 3, BackoffMs = 0 },
                    OnFail = "skip"
                },
                new PlannedAction { Type = ActionTypes.Log, Text = "after skipped action" }
            }
        };

        var result = await h.Executor.ExecutePlanAsync(plan);

        Assert.True(result.Success, result.Message);
        Assert.Equal(1, result.ActionsExecuted);
        Assert.Equal(0, result.ActionsFailed);
        Assert.Equal(0, h.User.ConfirmCalls);
        Assert.Equal(2, result.Entries.Count(e => e.Message.StartsWith("Retrying click_text", StringComparison.Ordinal)));
        Assert.Contains(result.Entries, e => e.Message.StartsWith("Skipping failed click_text", StringComparison.Ordinal));
        Assert.Contains("after skipped action", h.LogText);
    }

    [Fact]
    public async Task OnFailAskUser_AbortChoiceStopsPlan()
    {
        var user = new FakeUserInteraction { ConfirmResult = true, AskChoice = UserPromptChoice.Abort };
        using var h = new TestHarness(s => s.RequireConfirmation = false, user: user);
        var plan = new ActionPlan
        {
            Intent = "ask_user",
            Explanation = "Missing element with ask_user failure policy",
            Actions =
            {
                new PlannedAction { Type = ActionTypes.ClickText, Text = "Missing", Role = "button", OnFail = "ask_user" },
                new PlannedAction { Type = ActionTypes.Log, Text = "should not run" }
            }
        };

        var result = await h.Executor.ExecutePlanAsync(plan);

        Assert.False(result.Success);
        Assert.Equal(1, user.AskCalls);
        Assert.DoesNotContain("should not run", h.LogText);
        Assert.Equal(0, result.ActionsExecuted);
    }

    [Fact]
    public async Task LoopPrimitive_ExecutesInnerActionCountTimes()
    {
        using var h = new TestHarness(s => s.RequireConfirmation = false);
        var plan = new ActionPlan
        {
            Intent = "loop_log",
            Explanation = "Loop a harmless log action three times",
            Actions =
            {
                new PlannedAction
                {
                    Type = ActionTypes.Loop,
                    Count = 3,
                    Actions = new List<PlannedAction> { new() { Type = ActionTypes.Log, Text = "loop-msg" } }
                }
            }
        };

        var loggedLoops = 0;
        h.Log.EntryAdded += entry =>
        {
            if (entry.Level == LogLevels.Info && entry.Category == "plan" && entry.Message == "loop-msg")
                Interlocked.Increment(ref loggedLoops);
        };

        var result = await h.Executor.ExecutePlanAsync(plan);

        Assert.True(result.Success, result.Message);
        Assert.Equal(3, loggedLoops);
        Assert.Equal(3, result.Entries.Count(e => e.Level == LogLevels.Action && e.ActionType == ActionTypes.Log));
    }

    [Fact]
    public async Task KillSwitch_DuringWait_AbortsPlanWithin100Milliseconds()
    {
        using var h = new TestHarness(s => s.RequireConfirmation = false);
        var plan = new ActionPlan
        {
            Intent = "long_wait",
            Explanation = "Wait five seconds, then log",
            Actions =
            {
                new PlannedAction { Type = ActionTypes.Wait, Ms = 5000 },
                new PlannedAction { Type = ActionTypes.Log, Text = "must not run after kill" }
            }
        };

        var planLogged = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Log.EntryAdded += entry =>
        {
            if (entry.Category == "executor" && entry.Message.StartsWith("Plan:", StringComparison.Ordinal))
                planLogged.TrySetResult(true);
        };

        var planTask = h.Executor.ExecutePlanAsync(plan, new ExecutionOptions { Source = "test" });
        var started = await Task.WhenAny(planLogged.Task, Task.Delay(3000));
        Assert.Same(planLogged.Task, started);
        await Task.Delay(60);

        var sw = Stopwatch.StartNew();
        h.Safety.Kill();
        var winner = await Task.WhenAny(planTask, Task.Delay(3000));
        sw.Stop();
        Assert.Same(planTask, winner);

        var result = await planTask;
        Assert.True(result.Cancelled);
        Assert.False(result.Success);
        Assert.Contains("Kill switch", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(sw.ElapsedMilliseconds < 100, $"Plan abort took {sw.ElapsedMilliseconds} ms after the kill switch.");
        Assert.DoesNotContain("must not run after kill", h.LogText);
    }
}
