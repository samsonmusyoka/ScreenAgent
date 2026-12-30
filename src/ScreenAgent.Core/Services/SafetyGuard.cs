using ScreenAgent.Core.Models;

namespace ScreenAgent.Core.Services;

public sealed class RateLimitDecision
{
    public bool Allowed { get; init; }
    public string? Reason { get; init; }
    public int TotalInWindow { get; init; }
}

/// <summary>
/// Non-bypassable safety layer. Forced-confirmation categories and rate ceilings are hard-coded constants;
/// AppSettings can only add confirmations or lower rate limits, never remove or raise these gates.
/// </summary>
public sealed class SafetyGuard : IDisposable
{
    public const int HardTotalActions = 30;
    public const int HardClicks = 20;
    public const int HardLikes = 3;
    public const int HardTypedCharacters = 400;
    public const int HardScriptExecutions = 2;
    public static readonly TimeSpan RateWindow = TimeSpan.FromSeconds(60);

    private static readonly HashSet<string> ForcedSystemActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "lock", "sleep", "shutdown", "restart", "logoff"
    };

    private readonly object _rateGate = new();
    private readonly TimeProvider _time;
    private readonly SettingsService? _settings;
    private readonly Queue<DateTimeOffset> _total = new();
    private readonly Queue<DateTimeOffset> _clicks = new();
    private readonly Queue<DateTimeOffset> _likes = new();
    private readonly Queue<(DateTimeOffset At, int Chars)> _typed = new();
    private readonly Queue<DateTimeOffset> _scripts = new();

    private CancellationTokenSource _killCts = new();
    private long _killTicks;

    public bool IsKilled => Volatile.Read(ref _killTicks) != 0;
    public DateTimeOffset? KilledAtUtc
    {
        get
        {
            var ticks = Volatile.Read(ref _killTicks);
            return ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero);
        }
    }

    public CancellationToken Token => _killCts.Token;
    public event Action? Killed;

    public SafetyGuard(SettingsService? settings = null, TimeProvider? timeProvider = null)
    {
        _settings = settings;
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Hard-coded list of action categories that always require explicit confirmation.</summary>
    public static bool IsHardForcedAction(PlannedAction action)
    {
        if (action is null) return false;
        if (action.Confirm == true) return true;

        var type = action.Type?.Trim().ToLowerInvariant() ?? string.Empty;
        switch (type)
        {
            case ActionTypes.ExecuteScript:
                return true;
            case ActionTypes.System:
                return ForcedSystemActions.Contains(action.Action ?? string.Empty);
            case ActionTypes.File:
                return string.Equals(action.Op, "delete", StringComparison.OrdinalIgnoreCase);
            case ActionTypes.SendMessage:
            case ActionTypes.Comment:
            case ActionTypes.Share:
            case ActionTypes.Follow:
            case ActionTypes.Unfollow:
                return true;
            case ActionTypes.Custom:
                return !string.IsNullOrWhiteSpace(action.Script);
            default:
                return false;
        }
    }

    /// <summary>Returns true if this action or any nested action is hard-forced or explicitly marked confirm:true.</summary>
    public static bool RequiresForcedConfirmation(PlannedAction action) => RequiresForcedConfirmation(action, 0);

    private static bool RequiresForcedConfirmation(PlannedAction? action, int depth)
    {
        if (action is null || depth > 20) return false;
        if (IsHardForcedAction(action)) return true;
        foreach (var child in EnumerateChildren(action))
            if (RequiresForcedConfirmation(child, depth + 1)) return true;
        return false;
    }

    public static bool PlanRequiresForcedConfirmation(ActionPlan plan)
    {
        if (plan.RequiresConfirmation) return true;
        return plan.Actions.Any(RequiresForcedConfirmation);
    }

    public static IEnumerable<PlannedAction> EnumerateChildren(PlannedAction action)
    {
        if (action.Actions is not null)
            foreach (var a in action.Actions) yield return a;
        if (action.Then is not null)
            foreach (var a in action.Then) yield return a;
        if (action.Else is not null)
            foreach (var a in action.Else) yield return a;
        if (action.Catch is not null)
            foreach (var a in action.Catch) yield return a;
        if (action.Finally is not null)
            foreach (var a in action.Finally) yield return a;
    }

    /// <summary>Aborts the current plan and every pending job within the cancellation propagation time.</summary>
    public void Kill()
    {
        CancellationTokenSource cts;
        lock (_rateGate)
        {
            if (IsKilled) return;
            cts = _killCts;
            Volatile.Write(ref _killTicks, DateTimeOffset.UtcNow.UtcTicks);
        }

        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        Killed?.Invoke();
    }

    public void ResetKill()
    {
        lock (_rateGate)
        {
            if (!IsKilled) return;
            _killCts.Dispose();
            _killCts = new CancellationTokenSource();
            Volatile.Write(ref _killTicks, 0);
        }
    }

    public CancellationTokenSource CreateLinkedTokenSource(CancellationToken ct) =>
        CancellationTokenSource.CreateLinkedTokenSource(Token, ct);

    public void ThrowIfKilled()
    {
        if (IsKilled) throw new OperationCanceledException("Kill switch activated.", Token);
    }

    private int Effective(int configured, int hardCap) => configured <= 0 ? hardCap : Math.Min(configured, hardCap);

    public RateLimitDecision Evaluate(PlannedAction action, DateTimeOffset? at = null)
    {
        var now = at ?? _time.GetUtcNow();
        var cost = ComputeCost(action);
        lock (_rateGate)
        {
            Prune(now);
            var limits = _settings?.Current.RateLimits ?? new RateLimitSettings();
            var maxTotal = Effective(limits.TotalActionsPerMinute, HardTotalActions);
            var maxClicks = Effective(limits.ClicksPerMinute, HardClicks);
            var maxLikes = Effective(limits.LikesPerMinute, HardLikes);
            var maxTyped = Effective(limits.TypedCharactersPerMinute, HardTypedCharacters);
            var maxScripts = Effective(limits.ScriptExecutionsPerMinute, HardScriptExecutions);

            string? reason = null;
            if (_total.Count + cost.Total > maxTotal)
                reason = $"Rate limit: {maxTotal} total actions per 60s exceeded.";
            else if (_clicks.Count + cost.Clicks > maxClicks)
                reason = $"Rate limit: {maxClicks} clicks per 60s exceeded.";
            else if (_likes.Count + cost.Likes > maxLikes)
                reason = $"Rate limit: {maxLikes} likes per 60s exceeded.";
            else if (_typed.Sum(x => x.Chars) + cost.TypedChars > maxTyped)
                reason = $"Rate limit: {maxTyped} typed characters per 60s exceeded.";
            else if (_scripts.Count + cost.Scripts > maxScripts)
                reason = $"Rate limit: {maxScripts} script executions per 60s exceeded.";

            return new RateLimitDecision { Allowed = reason is null, Reason = reason, TotalInWindow = _total.Count };
        }
    }

    public RateLimitDecision TryAcquire(PlannedAction action, DateTimeOffset? at = null)
    {
        var now = at ?? _time.GetUtcNow();
        var cost = ComputeCost(action);
        lock (_rateGate)
        {
            var decision = EvaluateLocked(action, now, cost);
            if (!decision.Allowed) return decision;

            for (var i = 0; i < cost.Total; i++) _total.Enqueue(now);
            for (var i = 0; i < cost.Clicks; i++) _clicks.Enqueue(now);
            for (var i = 0; i < cost.Likes; i++) _likes.Enqueue(now);
            if (cost.TypedChars > 0) _typed.Enqueue((now, cost.TypedChars));
            for (var i = 0; i < cost.Scripts; i++) _scripts.Enqueue(now);

            return new RateLimitDecision { Allowed = true, TotalInWindow = _total.Count };
        }
    }

    private RateLimitDecision EvaluateLocked(PlannedAction action, DateTimeOffset now, RateCost cost)
    {
        Prune(now);
        var limits = _settings?.Current.RateLimits ?? new RateLimitSettings();
        var maxTotal = Effective(limits.TotalActionsPerMinute, HardTotalActions);
        var maxClicks = Effective(limits.ClicksPerMinute, HardClicks);
        var maxLikes = Effective(limits.LikesPerMinute, HardLikes);
        var maxTyped = Effective(limits.TypedCharactersPerMinute, HardTypedCharacters);
        var maxScripts = Effective(limits.ScriptExecutionsPerMinute, HardScriptExecutions);

        string? reason = null;
        if (_total.Count + cost.Total > maxTotal) reason = $"Rate limit: {maxTotal} total actions per 60s exceeded.";
        else if (_clicks.Count + cost.Clicks > maxClicks) reason = $"Rate limit: {maxClicks} clicks per 60s exceeded.";
        else if (_likes.Count + cost.Likes > maxLikes) reason = $"Rate limit: {maxLikes} likes per 60s exceeded.";
        else if (_typed.Sum(x => x.Chars) + cost.TypedChars > maxTyped) reason = $"Rate limit: {maxTyped} typed characters per 60s exceeded.";
        else if (_scripts.Count + cost.Scripts > maxScripts) reason = $"Rate limit: {maxScripts} script executions per 60s exceeded.";

        return new RateLimitDecision { Allowed = reason is null, Reason = reason, TotalInWindow = _total.Count };
    }

    private void Prune(DateTimeOffset now)
    {
        var cutoff = now - RateWindow;
        while (_total.Count > 0 && _total.Peek() <= cutoff) _total.Dequeue();
        while (_clicks.Count > 0 && _clicks.Peek() <= cutoff) _clicks.Dequeue();
        while (_likes.Count > 0 && _likes.Peek() <= cutoff) _likes.Dequeue();
        while (_typed.Count > 0 && _typed.Peek().At <= cutoff) _typed.Dequeue();
        while (_scripts.Count > 0 && _scripts.Peek() <= cutoff) _scripts.Dequeue();
    }

    private sealed class RateCost
    {
        public int Total { get; init; } = 1;
        public int Clicks { get; init; }
        public int Likes { get; init; }
        public int TypedChars { get; init; }
        public int Scripts { get; init; }
    }

    private static RateCost ComputeCost(PlannedAction action)
    {
        var type = action.Type?.Trim().ToLowerInvariant() ?? string.Empty;
        return type switch
        {
            ActionTypes.ClickAt or ActionTypes.ClickText or ActionTypes.ClickVision =>
                new RateCost { Clicks = 1 },
            ActionTypes.Like => new RateCost { Clicks = 1, Likes = 1 },
            ActionTypes.Comment => new RateCost { Clicks = 1, TypedChars = action.Text?.Length ?? 0 },
            ActionTypes.SendMessage => new RateCost { Clicks = 1, TypedChars = action.Text?.Length ?? 0 },
            ActionTypes.Share or ActionTypes.Follow or ActionTypes.Unfollow or ActionTypes.Subscribe =>
                new RateCost { Clicks = 1 },
            ActionTypes.TypeText => new RateCost { TypedChars = action.Text?.Length ?? 0 },
            ActionTypes.ExecuteScript => new RateCost { Scripts = 1 },
            ActionTypes.Custom when !string.IsNullOrWhiteSpace(action.Script) => new RateCost { Scripts = 1 },
            _ => new RateCost()
        };
    }

    public void Dispose()
    {
        _killCts.Dispose();
    }
}
