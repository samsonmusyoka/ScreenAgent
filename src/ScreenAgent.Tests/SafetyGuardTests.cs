using System.Diagnostics;
using ScreenAgent.Core.Models;
using ScreenAgent.Core.Services;

namespace ScreenAgent.Tests;

public class SafetyGuardTests
{
    private static PlannedAction Action(string type) => new() { Type = type };

    [Fact]
    public void ForcedConfirmationCategories_AreHardCoded()
    {
        Assert.False(SafetyGuard.IsHardForcedAction(new PlannedAction { Type = ActionTypes.ClickAt, X = 1, Y = 2, Confirm = false }));
        Assert.True(SafetyGuard.IsHardForcedAction(new PlannedAction { Type = ActionTypes.ClickAt, X = 1, Y = 2, Confirm = true }));
        Assert.True(SafetyGuard.IsHardForcedAction(new PlannedAction { Type = ActionTypes.ExecuteScript, Script = "Get-Date", Confirm = false }));
        Assert.True(SafetyGuard.IsHardForcedAction(new PlannedAction { Type = ActionTypes.System, Action = "shutdown", Confirm = false }));
        Assert.True(SafetyGuard.IsHardForcedAction(new PlannedAction { Type = ActionTypes.System, Action = "lock" }));
        Assert.True(SafetyGuard.IsHardForcedAction(new PlannedAction { Type = ActionTypes.File, Op = "delete", Path = "x" }));
        Assert.True(SafetyGuard.IsHardForcedAction(new PlannedAction { Type = ActionTypes.SendMessage, App = "whatsapp", Text = "hi" }));
        Assert.True(SafetyGuard.IsHardForcedAction(new PlannedAction { Type = ActionTypes.Comment, Text = "hi" }));
        Assert.True(SafetyGuard.IsHardForcedAction(new PlannedAction { Type = ActionTypes.Share }));
        Assert.True(SafetyGuard.IsHardForcedAction(new PlannedAction { Type = ActionTypes.Follow }));
        Assert.True(SafetyGuard.IsHardForcedAction(new PlannedAction { Type = ActionTypes.Unfollow }));
        Assert.True(SafetyGuard.IsHardForcedAction(new PlannedAction { Type = ActionTypes.Custom, Script = "whoami" }));
        Assert.False(SafetyGuard.IsHardForcedAction(new PlannedAction { Type = ActionTypes.File, Op = "copy", Path = "x" }));
        Assert.False(SafetyGuard.IsHardForcedAction(new PlannedAction { Type = ActionTypes.System, Action = "screenshot" }));
        Assert.False(SafetyGuard.IsHardForcedAction(new PlannedAction { Type = ActionTypes.Custom, Name = "no-script" }));
    }

    [Fact]
    public void ForcedActions_AreDetectedInsideNestedFlow()
    {
        var plan = new ActionPlan
        {
            Intent = "nested",
            Actions =
            {
                new PlannedAction
                {
                    Type = ActionTypes.Try,
                    Actions = new List<PlannedAction> { new() { Type = ActionTypes.Wait, Ms = 1 } },
                    Finally = new List<PlannedAction>
                    {
                        new PlannedAction
                        {
                            Type = ActionTypes.If,
                            Then = new List<PlannedAction> { new() { Type = ActionTypes.Comment, Text = "nested comment" } }
                        }
                    }
                }
            }
        };

        Assert.True(SafetyGuard.RequiresForcedConfirmation(plan.Actions[0]));
        Assert.True(SafetyGuard.PlanRequiresForcedConfirmation(plan));
    }

    [Fact]
    public void Likes_AreCappedAtThreePerSixtySeconds()
    {
        using var guard = new SafetyGuard();
        var t0 = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var like = Action(ActionTypes.Like);

        for (var i = 0; i < SafetyGuard.HardLikes; i++)
            Assert.True(guard.TryAcquire(like, t0.AddMilliseconds(i)).Allowed);

        var denied = guard.TryAcquire(like, t0.AddSeconds(1));
        Assert.False(denied.Allowed);
        Assert.Contains("likes", denied.Reason, StringComparison.OrdinalIgnoreCase);

        // The window is a rolling 60 seconds: still denied at +59s, allowed once the entries are older than 60s.
        Assert.False(guard.TryAcquire(like, t0.AddSeconds(59)).Allowed);
        Assert.True(guard.TryAcquire(like, t0.AddSeconds(60.001)).Allowed);
    }

    [Fact]
    public void Clicks_AreCappedAtTwentyPerSixtySeconds()
    {
        using var guard = new SafetyGuard();
        var t0 = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var click = new PlannedAction { Type = ActionTypes.ClickAt, X = 1, Y = 1 };

        for (var i = 0; i < SafetyGuard.HardClicks; i++)
            Assert.True(guard.TryAcquire(click, t0).Allowed);

        var denied = guard.TryAcquire(click, t0);
        Assert.False(denied.Allowed);
        Assert.Contains("clicks", denied.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TypedCharacters_AreCappedAtFourHundredPerSixtySeconds()
    {
        using var guard = new SafetyGuard();
        var t0 = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

        Assert.True(guard.TryAcquire(new PlannedAction { Type = ActionTypes.TypeText, Text = new string('a', 400) }, t0).Allowed);
        var denied = guard.TryAcquire(new PlannedAction { Type = ActionTypes.TypeText, Text = "x" }, t0);
        Assert.False(denied.Allowed);
        Assert.Contains("typed", denied.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ScriptExecutions_AreCappedAtTwoPerSixtySeconds()
    {
        using var guard = new SafetyGuard();
        var t0 = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var script = new PlannedAction { Type = ActionTypes.ExecuteScript, Script = "Get-Date" };

        Assert.True(guard.TryAcquire(script, t0).Allowed);
        Assert.True(guard.TryAcquire(script, t0).Allowed);
        var denied = guard.TryAcquire(script, t0);
        Assert.False(denied.Allowed);
        Assert.Contains("script", denied.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TotalActions_AreCappedAtThirtyPerSixtySeconds()
    {
        using var guard = new SafetyGuard();
        var t0 = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var wait = new PlannedAction { Type = ActionTypes.Wait, Ms = 1 };

        for (var i = 0; i < SafetyGuard.HardTotalActions; i++)
            Assert.True(guard.TryAcquire(wait, t0).Allowed);

        var denied = guard.TryAcquire(wait, t0);
        Assert.False(denied.Allowed);
        Assert.Contains("total actions", denied.Reason, StringComparison.OrdinalIgnoreCase);

        // Different action type still counts against the total bucket.
        Assert.False(guard.TryAcquire(new PlannedAction { Type = ActionTypes.Log, Text = "x" }, t0).Allowed);
    }

    [Fact]
    public void Settings_CanOnlyLowerHardCeilings()
    {
        using var h = new TestHarness(s =>
        {
            s.RateLimits.TotalActionsPerMinute = 999;
            s.RateLimits.ClicksPerMinute = 999;
            s.RateLimits.LikesPerMinute = 999;
            s.RateLimits.TypedCharactersPerMinute = 99999;
            s.RateLimits.ScriptExecutionsPerMinute = 99;
        });

        var limits = h.Settings.Current.RateLimits;
        Assert.Equal(SafetyGuard.HardTotalActions, limits.TotalActionsPerMinute);
        Assert.Equal(SafetyGuard.HardClicks, limits.ClicksPerMinute);
        Assert.Equal(SafetyGuard.HardLikes, limits.LikesPerMinute);
        Assert.Equal(SafetyGuard.HardTypedCharacters, limits.TypedCharactersPerMinute);
        Assert.Equal(SafetyGuard.HardScriptExecutions, limits.ScriptExecutionsPerMinute);

        using var lowered = new TestHarness(s =>
        {
            s.RateLimits.LikesPerMinute = 1;
            s.RateLimits.TotalActionsPerMinute = 2;
        });
        var t0 = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        Assert.True(lowered.Safety.TryAcquire(Action(ActionTypes.Like), t0).Allowed);
        var deniedLike = lowered.Safety.TryAcquire(Action(ActionTypes.Like), t0);
        Assert.False(deniedLike.Allowed);
        Assert.Contains("likes", deniedLike.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.True(lowered.Safety.TryAcquire(new PlannedAction { Type = ActionTypes.Wait, Ms = 1 }, t0).Allowed);
        Assert.False(lowered.Safety.TryAcquire(new PlannedAction { Type = ActionTypes.Log, Text = "x" }, t0).Allowed);
    }

    [Fact]
    public async Task Kill_CancelsTokenSynchronouslyAndFiresEvent()
    {
        using var guard = new SafetyGuard();
        var fired = 0;
        guard.Killed += () => Interlocked.Increment(ref fired);
        var token = guard.Token;
        var canceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = token.Register(() => canceled.TrySetResult(true));

        var sw = Stopwatch.StartNew();
        guard.Kill();
        var winner = await Task.WhenAny(canceled.Task, Task.Delay(1000));
        sw.Stop();

        Assert.Same(canceled.Task, winner);
        Assert.True(await canceled.Task);
        Assert.True(sw.ElapsedMilliseconds < 100, $"Kill switch cancellation took {sw.ElapsedMilliseconds} ms.");
        Assert.Equal(1, fired);
        Assert.True(guard.IsKilled);
        Assert.NotNull(guard.KilledAtUtc);
        Assert.True(token.IsCancellationRequested);
        Assert.Throws<OperationCanceledException>(() => guard.ThrowIfKilled());

        guard.Kill();
        Assert.Equal(1, fired);
    }

    [Fact]
    public void ResetKill_CreatesFreshToken()
    {
        using var guard = new SafetyGuard();
        var oldToken = guard.Token;
        guard.Kill();
        guard.ResetKill();

        Assert.False(guard.IsKilled);
        Assert.Null(guard.KilledAtUtc);
        Assert.True(oldToken.IsCancellationRequested);
        Assert.False(guard.Token.IsCancellationRequested);
        Assert.NotEqual(oldToken, guard.Token);
        guard.ThrowIfKilled();
    }
}
