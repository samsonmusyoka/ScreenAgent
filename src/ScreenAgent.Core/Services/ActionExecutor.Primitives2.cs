using System.Diagnostics;
using System.Drawing.Imaging;
using System.Text;
using System.Text.Json;
using ScreenAgent.Core.Models;

namespace ScreenAgent.Core.Services;

public sealed partial class ActionExecutor
{
    // ================================================================ social / app sugar

    private async Task<ActionOutcome> LikeAsync(ExecutionContext ctx, CancellationToken ct)
    {
        InteractiveElement? target = ctx.CurrentElement;
        if (target is null)
        {
            var state = await _screens.GetFreshStateAsync(ct).ConfigureAwait(false);
            target = FindElement(state, new[] { "Like", "Like this", "Liked", "Thumbs up", "Upvote", "Love" }, "any", 0, null, out _);
        }

        if (target is not null)
        {
            _input.Click((int)Math.Round(target.Bounds.CenterX), (int)Math.Round(target.Bounds.CenterY), "left", 1);
            await Task.Delay(300, ct).ConfigureAwait(false);
            return ActionOutcome.Ok($"Clicked Like on \"{target.Name}\"");
        }

        if (ctx.Options.AllowAgentLoop && _agentLoop is not null)
        {
            AddLog(ctx, LogLevels.Info, "No Like control found directly; falling back to agent_loop.", "executor");
            var loop = await _agentLoop.RunAsync("like the current post or video", 4, null, ct).ConfigureAwait(false);
            return loop.Success ? ActionOutcome.Ok(loop.Message) : ActionOutcome.Fail(loop.Message);
        }

        return ActionOutcome.Fail("No Like button or element was found on the current screen.");
    }

    private async Task<ActionOutcome> CommentAsync(PlannedAction action, ExecutionContext ctx, CancellationToken ct)
    {
        var text = ctx.Resolve(action.Text).Trim();
        if (text.Length == 0) return ActionOutcome.Fail("comment requires text.");
        var state = await _screens.GetFreshStateAsync(ct).ConfigureAwait(false);
        var target = FindElement(state, new[] { "Comment", "Reply", "Add a comment", "Write a comment", "Post your reply" }, "any", 0, null, out var error);
        if (target is null) return ActionOutcome.Fail("Could not find a Comment/Reply control: " + error);
        _input.Click((int)Math.Round(target.Bounds.CenterX), (int)Math.Round(target.Bounds.CenterY), "left", 1);
        await Task.Delay(500, ct).ConfigureAwait(false);
        _input.TypeText(text);
        await Task.Delay(200, ct).ConfigureAwait(false);
        _input.PressKey("ENTER");
        await Task.Delay(350, ct).ConfigureAwait(false);
        return ActionOutcome.Ok($"Posted comment ({text.Length} chars).");
    }

    private async Task<ActionOutcome> ShareAsync(PlannedAction action, ExecutionContext ctx, CancellationToken ct)
    {
        var state = await _screens.GetFreshStateAsync(ct).ConfigureAwait(false);
        var target = FindElement(state, new[] { "Share", "Share post", "Share video", "Repost" }, "any", 0, null, out var error);
        if (target is null) return ActionOutcome.Fail("Could not find a Share control: " + error);
        _input.Click((int)Math.Round(target.Bounds.CenterX), (int)Math.Round(target.Bounds.CenterY), "left", 1);
        await Task.Delay(600, ct).ConfigureAwait(false);

        var to = ctx.Resolve(GetToText(action)).Trim();
        if (to.Length > 0)
        {
            var state2 = await _screens.GetFreshStateAsync(ct).ConfigureAwait(false);
            var recipient = FindElement(state2, new[] { to }, "any", 0, null, out var error2);
            if (recipient is null) return ActionOutcome.Fail($"Share menu opened but recipient '{to}' was not found: {error2}");
            _input.Click((int)Math.Round(recipient.Bounds.CenterX), (int)Math.Round(recipient.Bounds.CenterY), "left", 1);
            await Task.Delay(400, ct).ConfigureAwait(false);
            _input.PressKey("ENTER");
            await Task.Delay(300, ct).ConfigureAwait(false);
        }

        return ActionOutcome.Ok("Shared.");
    }

    private async Task<ActionOutcome> ClickNamedAsync(string[] names, string label, CancellationToken ct)
    {
        var state = await _screens.GetFreshStateAsync(ct).ConfigureAwait(false);
        var target = FindElement(state, names, "any", 0, null, out var error);
        if (target is null) return ActionOutcome.Fail($"Could not find {label} control: {error}");
        _input.Click((int)Math.Round(target.Bounds.CenterX), (int)Math.Round(target.Bounds.CenterY), "left", 1);
        await Task.Delay(350, ct).ConfigureAwait(false);
        return ActionOutcome.Ok($"{label}: clicked \"{target.Name}\"");
    }

    private async Task<ActionOutcome> UnfollowAsync(CancellationToken ct)
    {
        var state = await _screens.GetFreshStateAsync(ct).ConfigureAwait(false);
        var target = FindElement(state, new[] { "Following", "Unfollow", "Friends" }, "any", 0, null, out var error);
        if (target is null) return ActionOutcome.Fail("Could not find a Following/Unfollow control: " + error);
        _input.Click((int)Math.Round(target.Bounds.CenterX), (int)Math.Round(target.Bounds.CenterY), "left", 1);
        await Task.Delay(600, ct).ConfigureAwait(false);
        var state2 = await _screens.GetFreshStateAsync(ct).ConfigureAwait(false);
        var confirm = FindElement(state2, new[] { "Unfollow" }, "any", 0, null, out _);
        if (confirm is not null)
        {
            _input.Click((int)Math.Round(confirm.Bounds.CenterX), (int)Math.Round(confirm.Bounds.CenterY), "left", 1);
            await Task.Delay(350, ct).ConfigureAwait(false);
        }
        return ActionOutcome.Ok("Unfollowed.");
    }

    private async Task<ActionOutcome> SendMessageAsync(PlannedAction action, ExecutionContext ctx, CancellationToken ct)
    {
        var app = (action.App ?? "whatsapp").Trim().ToLowerInvariant();
        var contact = ctx.Resolve(GetToText(action)).Trim();
        var text = ctx.Resolve(action.Text).Trim();
        if (contact.Length == 0) return ActionOutcome.Fail("send_message requires a recipient in 'to'.");
        if (text.Length == 0) return ActionOutcome.Fail("send_message requires text.");

        var (processName, launchPath) = app switch
        {
            "whatsapp" => ("WhatsApp", "whatsapp:"),
            "telegram" => ("Telegram", "tg:"),
            "discord" => ("Discord", "discord:"),
            "signal" => ("Signal", "signal:"),
            "slack" => ("Slack", "slack:"),
            "teams" or "microsoft teams" => ("ms-teams", "msteams:"),
            "messenger" => ("Messenger", "fb-messenger:"),
            _ => (action.App ?? "whatsapp", (action.App ?? "whatsapp") + ":")
        };

        var window = _windows.FindWindow(process: processName);
        if (window is null)
        {
            _windows.LaunchApp(launchPath, null, waitForWindow: false);
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline && window is null)
            {
                await Task.Delay(350, ct).ConfigureAwait(false);
                window = _windows.FindWindow(process: processName);
            }
        }

        if (window is null) return ActionOutcome.Fail($"Could not open {app}. Install the desktop app or sign in to it first.");
        if (_windows.FocusWindow(process: processName) is null) return ActionOutcome.Fail($"Could not focus {app}.");
        await Task.Delay(600, ct).ConfigureAwait(false);

        // Search for the contact (Ctrl+F works in WhatsApp, Telegram, Discord and Slack desktop chats).
        _input.PressKey("CTRL+F");
        await Task.Delay(250, ct).ConfigureAwait(false);
        _input.TypeText(contact);
        await Task.Delay(900, ct).ConfigureAwait(false);
        _input.PressKey("ENTER");
        await Task.Delay(900, ct).ConfigureAwait(false);
        _input.TypeText(text);
        await Task.Delay(200, ct).ConfigureAwait(false);
        _input.PressKey("ENTER");
        await Task.Delay(400, ct).ConfigureAwait(false);
        return ActionOutcome.Ok($"Sent message to {contact} on {app}.");
    }

    // ================================================================ waits / flow control

    private async Task<ActionOutcome> WaitForStateAsync(Func<ScreenState, bool> predicate, string description, int timeoutMs, CancellationToken ct)
    {
        var timeout = Math.Clamp(timeoutMs <= 0 ? 10000 : timeoutMs, 100, 120000);
        var deadline = DateTime.UtcNow.AddMilliseconds(timeout);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            _safety.ThrowIfKilled();
            var state = _screens.CachedState;
            if (state is null || (DateTime.UtcNow - state.CapturedAtUtc).TotalMilliseconds > 1200)
            {
                try { state = await _screens.GetFreshStateAsync(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested || _safety.IsKilled) { throw; }
                catch { state = _screens.CachedState; }
            }

            if (state is not null && predicate(state)) return ActionOutcome.Ok("Observed " + description);
            if (DateTime.UtcNow >= deadline) return ActionOutcome.Fail($"Timed out after {timeout} ms waiting for {description}.");
            await Task.Delay(500, ct).ConfigureAwait(false);
        }
    }

    private async Task<ActionOutcome> ExecuteChildrenAsync(List<PlannedAction>? children, ExecutionContext ctx, int depth, CancellationToken ct)
    {
        if (children is null || children.Count == 0) return ActionOutcome.Ok();
        string? lastOutput = null;
        foreach (var child in children)
        {
            ct.ThrowIfCancellationRequested();
            _safety.ThrowIfKilled();
            var outcome = await ExecuteWithPolicyAsync(child, ctx, depth + 1).ConfigureAwait(false);
            if (outcome.Output is not null)
            {
                lastOutput = outcome.Output;
                ctx.LastResult = outcome.Output;
            }
            if (!outcome.Success) return outcome;
        }
        return ActionOutcome.Ok(lastOutput);
    }

    private static bool EvaluateCondition(ConditionSpec? condition, ScreenState state)
    {
        if (condition is null) return false;
        var matched = false;
        if (!string.IsNullOrWhiteSpace(condition.TextVisible))
        {
            if (!state.AllText.Contains(condition.TextVisible, StringComparison.OrdinalIgnoreCase)) return false;
            matched = true;
        }
        if (!string.IsNullOrWhiteSpace(condition.UrlContains))
        {
            if (!state.Url.Contains(condition.UrlContains, StringComparison.OrdinalIgnoreCase)) return false;
            matched = true;
        }
        if (!string.IsNullOrWhiteSpace(condition.WindowTitle))
        {
            if (!state.ActiveWindow.Title.Contains(condition.WindowTitle, StringComparison.OrdinalIgnoreCase)) return false;
            matched = true;
        }
        if (!string.IsNullOrWhiteSpace(condition.ElementPresent))
        {
            if (!state.InteractiveElements.Any(e => e.Name.Contains(condition.ElementPresent, StringComparison.OrdinalIgnoreCase))) return false;
            matched = true;
        }
        return matched;
    }

    private async Task<ActionOutcome> IfAsync(PlannedAction action, ExecutionContext ctx, int depth, CancellationToken ct)
    {
        var state = await TryGetStateAsync(ct).ConfigureAwait(false) ?? new ScreenState();
        var branch = EvaluateCondition(action.Condition, state) ? action.Then : action.Else;
        if (branch is null || branch.Count == 0) return ActionOutcome.Ok();
        return await ExecuteChildrenAsync(branch, ctx, depth, ct).ConfigureAwait(false);
    }

    private async Task<ActionOutcome> LoopAsync(PlannedAction action, ExecutionContext ctx, int depth, CancellationToken ct)
    {
        var count = Math.Clamp(action.Count ?? 1, 1, 1000);
        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            _safety.ThrowIfKilled();
            var outcome = await ExecuteChildrenAsync(action.Actions, ctx, depth, ct).ConfigureAwait(false);
            if (!outcome.Success) return outcome;
        }
        return ActionOutcome.Ok($"Completed {count} loop iteration(s).");
    }

    private async Task<ActionOutcome> ForEachElementAsync(PlannedAction action, ExecutionContext ctx, int depth, CancellationToken ct)
    {
        var max = Math.Clamp(action.Max ?? 10, 1, 100);
        var state = await _screens.GetFreshStateAsync(ct).ConfigureAwait(false);
        var role = action.Role;
        var matching = action.Matching ?? string.Empty;
        var candidates = state.InteractiveElements
            .Where(e => e.IsEnabled && !string.IsNullOrWhiteSpace(e.Name) && e.Bounds.Width > 1 && e.Bounds.Height > 1)
            .Where(e => RoleMatches(role, e.Type))
            .Where(e => matching.Length == 0 || e.Name.Contains(matching, StringComparison.OrdinalIgnoreCase))
            .Where(e => !e.Name.StartsWith("Unlike", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => Math.Round(e.Bounds.Y / 12.0))
            .ThenBy(e => e.Bounds.X)
            .Take(max)
            .ToList();

        if (candidates.Count == 0) return ActionOutcome.Ok("No matching elements were found.");

        var previous = ctx.CurrentElement;
        var processed = 0;
        try
        {
            foreach (var element in candidates)
            {
                ct.ThrowIfCancellationRequested();
                _safety.ThrowIfKilled();
                ctx.CurrentElement = element;
                var outcome = await ExecuteChildrenAsync(action.Actions, ctx, depth, ct).ConfigureAwait(false);
                if (!outcome.Success) return outcome;
                processed++;
            }
        }
        finally
        {
            ctx.CurrentElement = previous;
        }

        return ActionOutcome.Ok($"Processed {processed} element(s).");
    }

    private async Task<ActionOutcome> TryAsync(PlannedAction action, ExecutionContext ctx, int depth, CancellationToken ct)
    {
        var main = await ExecuteChildrenAsync(action.Actions, ctx, depth, ct).ConfigureAwait(false);
        if (main.AbortPlan) return main;

        if (main.Success)
        {
            if (action.Finally is { Count: > 0 })
            {
                var fin = await ExecuteChildrenAsync(action.Finally, ctx, depth, ct).ConfigureAwait(false);
                if (!fin.Success) return fin;
            }
            return main;
        }

        if (action.Catch is { Count: > 0 })
        {
            var caught = await ExecuteChildrenAsync(action.Catch, ctx, depth, ct).ConfigureAwait(false);
            if (caught.AbortPlan) return caught;
            if (action.Finally is { Count: > 0 })
            {
                var fin = await ExecuteChildrenAsync(action.Finally, ctx, depth, ct).ConfigureAwait(false);
                if (!fin.Success) return fin;
            }
            return caught;
        }

        if (action.Finally is { Count: > 0 })
        {
            var fin = await ExecuteChildrenAsync(action.Finally, ctx, depth, ct).ConfigureAwait(false);
            if (!fin.Success) return fin;
        }
        return main;
    }

    private async Task<ActionOutcome> ParallelAsync(PlannedAction action, ExecutionContext ctx, int depth, CancellationToken ct)
    {
        if (action.Actions is null || action.Actions.Count == 0) return ActionOutcome.Ok();
        var tasks = action.Actions.Select(a => ExecuteWithPolicyAsync(a, ctx, depth + 1)).ToArray();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        var failed = results.FirstOrDefault(r => !r.Success);
        if (failed is not null) return failed;
        return ActionOutcome.Ok($"Completed {results.Length} parallel action(s).");
    }

    // ================================================================ scripts / system / screenshots

    private async Task<ActionOutcome> ExecuteScriptAsync(PlannedAction action, ExecutionContext ctx, CancellationToken ct)
    {
        var script = ctx.Resolve(action.Script);
        if (string.IsNullOrWhiteSpace(script)) return ActionOutcome.Fail("execute_script requires a script.");
        var language = (action.Language ?? "powershell").Trim().ToLowerInvariant();
        return await RunScriptAsync(language, script, Math.Clamp(action.TimeoutMs ?? 30000, 1000, 600000), ct).ConfigureAwait(false);
    }

    private async Task<ActionOutcome> RunScriptAsync(string language, string script, int timeoutMs, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        switch (language.ToLowerInvariant())
        {
            case "powershell":
            case "pwsh":
                psi.FileName = language.Equals("pwsh", StringComparison.OrdinalIgnoreCase) ? "pwsh.exe" : "powershell.exe";
                psi.ArgumentList.Add("-NoProfile");
                psi.ArgumentList.Add("-NonInteractive");
                psi.ArgumentList.Add("-ExecutionPolicy");
                psi.ArgumentList.Add("Bypass");
                psi.ArgumentList.Add("-Command");
                psi.ArgumentList.Add(script);
                break;
            case "cmd":
                psi.FileName = "cmd.exe";
                psi.ArgumentList.Add("/c");
                psi.ArgumentList.Add(script);
                break;
            case "python":
                psi.FileName = "python.exe";
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add(script);
                break;
            default:
                return ActionOutcome.Fail($"Unsupported script language '{language}'. Use powershell, cmd or python.");
        }

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start()) return ActionOutcome.Fail("The script process could not be started.");
        }
        catch (Exception ex)
        {
            return ActionOutcome.Fail($"Could not start {psi.FileName}: {ex.Message}");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(timeoutMs);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            return ActionOutcome.Fail($"Script timed out after {timeoutMs} ms and was terminated.");
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw;
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        var combined = (stdout + (string.IsNullOrWhiteSpace(stderr) ? string.Empty : Environment.NewLine + "[stderr] " + stderr)).Trim();
        if (process.ExitCode != 0)
            return ActionOutcome.Fail($"Script exited with code {process.ExitCode}. {(combined.Length > 0 ? Truncate(combined, 1500) : string.Empty)}");
        return ActionOutcome.Ok(combined.Length > 4000 ? Truncate(combined, 4000) : combined);
    }

    private async Task<ActionOutcome> SystemAsync(PlannedAction action, ExecutionContext ctx, CancellationToken ct)
    {
        switch ((action.Action ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "lock":
                if (!NativeMethods.LockWorkStation()) return ActionOutcome.Fail("Windows refused the lock request.");
                return ActionOutcome.Ok("Workstation locked.");
            case "sleep":
                if (!NativeMethods.SetSuspendState(false, true, true)) return ActionOutcome.Fail("Windows refused the sleep request.");
                return ActionOutcome.Ok("Entering sleep.");
            case "shutdown":
                Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 0") { UseShellExecute = false, CreateNoWindow = true });
                return ActionOutcome.Ok("Shutdown initiated.");
            case "restart":
                Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 0") { UseShellExecute = false, CreateNoWindow = true });
                return ActionOutcome.Ok("Restart initiated.");
            case "logoff":
                Process.Start(new ProcessStartInfo("shutdown.exe", "/l") { UseShellExecute = false, CreateNoWindow = true });
                return ActionOutcome.Ok("Logoff initiated.");
            case "screenshot":
                return await ScreenshotAsync(new PlannedAction { Type = ActionTypes.Screenshot, Path = action.Path, Region = action.Region }, ctx, ct).ConfigureAwait(false);
            default:
                return ActionOutcome.Fail($"Unknown system action '{action.Action}'.");
        }
    }

    private async Task<ActionOutcome> ScreenshotAsync(PlannedAction action, ExecutionContext ctx, CancellationToken ct)
    {
        var snapshot = await _screens.CaptureAsync(ct, action.Region).ConfigureAwait(false);
        try
        {
            if (snapshot.Frame is null) return ActionOutcome.Fail("Screen capture returned no image.");
            string path;
            var requested = Environment.ExpandEnvironmentVariables(ctx.Resolve(action.Path).Trim());
            if (requested.Length == 0)
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "ScreenAgent");
                Directory.CreateDirectory(dir);
                path = Path.Combine(dir, $"screen-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png");
            }
            else
            {
                path = Path.GetFullPath(requested);
                if (Directory.Exists(path) || requested.EndsWith("\\", StringComparison.Ordinal) || requested.EndsWith("/", StringComparison.Ordinal))
                {
                    Directory.CreateDirectory(path);
                    path = Path.Combine(path, $"screen-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png");
                }
                else if (string.IsNullOrEmpty(Path.GetExtension(path)))
                {
                    path += ".png";
                }
                EnsureParent(path);
            }

            snapshot.Frame.Save(path, ImageFormat.Png);
            await Task.Yield();
            return ActionOutcome.Ok(path);
        }
        finally
        {
            snapshot.Frame?.Dispose();
            snapshot.Frame = null;
        }
    }

    private async Task<ActionOutcome> ScheduleActionAsync(PlannedAction action, ExecutionContext ctx, CancellationToken ct)
    {
        if (_scheduler is null) return ActionOutcome.Fail("Scheduler is not attached.");
        var actions = action.Actions?.ToList() ?? new List<PlannedAction>();
        if (actions.Count == 0) return ActionOutcome.Fail("schedule requires nested actions.");
        if (actions.Any(a => string.Equals(a.Type, ActionTypes.Schedule, StringComparison.OrdinalIgnoreCase)))
            return ActionOutcome.Fail("Nested schedule actions are not supported.");

        var at = GetOptionalString(action.At);
        if (!string.IsNullOrWhiteSpace(at) && at.Contains(',') && at.TrimStart().StartsWith("[")) at = null;
        var plan = new ActionPlan
        {
            Intent = "scheduled_action",
            Explanation = action.Text ?? "Scheduled action",
            Actions = actions,
            Schedule = new ScheduleSpec { At = at, DelaySeconds = action.DelaySeconds, Repeat = action.Repeat },
            RequiresConfirmation = action.Confirm == true || actions.Any(SafetyGuard.RequiresForcedConfirmation)
        };
        var job = await _scheduler.ScheduleAsync(plan, ct).ConfigureAwait(false);
        return ActionOutcome.Ok($"Scheduled job {job.Id} for {job.DueTimeUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}.");
    }

    private async Task<ActionOutcome> CustomAsync(PlannedAction action, ExecutionContext ctx, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(action.Script))
        {
            return await RunScriptAsync("powershell", ctx.Resolve(action.Script), Math.Clamp(action.TimeoutMs ?? 30000, 1000, 600000), ct).ConfigureAwait(false);
        }

        if (_agentLoop is not null && ctx.Options.AllowAgentLoop)
        {
            var name = (action.Name ?? "custom action").Replace('_', ' ').Trim();
            var parameters = action.Params is { Count: > 0 } ? " with parameters " + JsonSerializer.Serialize(action.Params, ActionJson.Options) : string.Empty;
            var loop = await _agentLoop.RunAsync($"perform the custom action: {name}{parameters}", action.MaxSteps ?? 8, action.StopWhen, ct).ConfigureAwait(false);
            return loop.Success ? ActionOutcome.Ok(loop.Message) : ActionOutcome.Fail(loop.Message);
        }

        return ActionOutcome.Fail("custom action has no script and the agent loop fallback is unavailable.");
    }
}
