using System.Diagnostics;
using System.Drawing.Imaging;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ScreenAgent.Core.Models;

namespace ScreenAgent.Core.Services;

public sealed partial class ActionExecutor
{
    private async Task<ActionOutcome> ExecutePrimitiveAsync(PlannedAction action, ExecutionContext ctx, int depth)
    {
        var type = action.Type.Trim().ToLowerInvariant();
        var ct = ctx.Token;
        switch (type)
        {
            // ---------------- planning / reasoning
            case ActionTypes.DescribeScreen:
                return await DescribeScreenAsync(ct).ConfigureAwait(false);
            case ActionTypes.ReadScreen:
                return await ReadScreenAsync(action, ctx, ct).ConfigureAwait(false);
            case ActionTypes.AskLlm:
                return await AskLlmAsync(action, ctx, ct).ConfigureAwait(false);
            case ActionTypes.AgentLoop:
                return await AgentLoopActionAsync(action, ctx, ct).ConfigureAwait(false);

            // ---------------- navigation
            case ActionTypes.OpenUrl:
                return await OpenUrlAsync(action.Url ?? string.Empty, ct).ConfigureAwait(false);
            case ActionTypes.Search:
                return await SearchAsync(action.Engine, action.Query ?? string.Empty, ct).ConfigureAwait(false);
            case ActionTypes.Navigate:
                return await NavigateAsync(action.History, ct).ConfigureAwait(false);
            case ActionTypes.OpenTab:
                return await OpenTabAsync(action.Url, ctx, ct).ConfigureAwait(false);
            case ActionTypes.CloseTab:
                _input.PressKey("CTRL+W");
                await Task.Delay(200, ct).ConfigureAwait(false);
                return ActionOutcome.Ok("Closed tab.");
            case ActionTypes.Bookmark:
                return await BookmarkAsync(action, ctx, ct).ConfigureAwait(false);

            // ---------------- window management
            case ActionTypes.ListWindows:
                var list = string.Join(Environment.NewLine, _windows.ListWindows().Select(w => w.ToString()));
                return ActionOutcome.Ok(list);
            case ActionTypes.FocusWindow:
                var focused = _windows.FocusWindow(action.TitleContains, action.Process);
                if (focused is null) return ActionOutcome.Fail($"No window matched title '{action.TitleContains}' / process '{action.Process}'.");
                await Task.Delay(200, ct).ConfigureAwait(false);
                return ActionOutcome.Ok("Focused " + focused.Title);
            case ActionTypes.LaunchApp:
                return await LaunchAppAsync(action, ct).ConfigureAwait(false);
            case ActionTypes.CloseWindow:
                if (string.IsNullOrWhiteSpace(action.TitleContains) && string.IsNullOrWhiteSpace(action.Process))
                    return ActionOutcome.Fail("close_window requires titleContains or process.");
                if (!_windows.CloseWindow(action.TitleContains, action.Process))
                    return ActionOutcome.Fail($"No window matched title '{action.TitleContains}' / process '{action.Process}'.");
                await Task.Delay(300, ct).ConfigureAwait(false);
                return ActionOutcome.Ok("Sent close request.");
            case ActionTypes.WindowState:
                var stateResult = _windows.SetWindowState(action.Action ?? string.Empty, action.TitleContains, action.Process);
                await Task.Delay(250, ct).ConfigureAwait(false);
                return ActionOutcome.Ok(stateResult);
            case ActionTypes.SwitchApp:
                _windows.SwitchApp();
                await Task.Delay(300, ct).ConfigureAwait(false);
                return ActionOutcome.Ok("Switched app.");
            case ActionTypes.Desktop:
                _windows.ShowDesktop();
                await Task.Delay(300, ct).ConfigureAwait(false);
                return ActionOutcome.Ok("Showing desktop.");

            // ---------------- pointer
            case ActionTypes.MoveMouse:
                if (action.X is null || action.Y is null) return ActionOutcome.Fail("move_mouse requires x and y.");
                _input.MoveMouse(action.X.Value, action.Y.Value, action.Smooth ?? true);
                return ActionOutcome.Ok();
            case ActionTypes.Hover:
                if (action.X is null || action.Y is null) return ActionOutcome.Fail("hover requires x and y.");
                _input.Hover(action.X.Value, action.Y.Value);
                return ActionOutcome.Ok();
            case ActionTypes.ClickAt:
                return await ClickAtAsync(action, ctx, ct).ConfigureAwait(false);
            case ActionTypes.ClickText:
                return await ClickTextAsync(action, ctx, ct).ConfigureAwait(false);
            case ActionTypes.ClickVision:
                return await ClickVisionAsync(action, ctx, ct).ConfigureAwait(false);
            case ActionTypes.Drag:
                return await DragAsync(action, ct).ConfigureAwait(false);
            case ActionTypes.Scroll:
                return await ScrollAsync(action, ctx, ct).ConfigureAwait(false);

            // ---------------- keyboard / text
            case ActionTypes.TypeText:
                return await TypeTextAsync(action, ctx, ct).ConfigureAwait(false);
            case ActionTypes.PressKey:
                return await PressKeyAsync(action, ct).ConfigureAwait(false);
            case ActionTypes.HotkeySequence:
                if (action.Sequence is null || action.Sequence.Count == 0) return ActionOutcome.Fail("hotkey_sequence requires sequence.");
                _input.HotkeySequence(action.Sequence);
                await Task.Delay(100, ct).ConfigureAwait(false);
                return ActionOutcome.Ok();
            case ActionTypes.SelectAll:
                _input.SelectAll();
                return ActionOutcome.Ok();
            case ActionTypes.ClearField:
                _input.ClearField();
                return ActionOutcome.Ok();
            case ActionTypes.Paste:
                _input.Paste();
                return ActionOutcome.Ok();
            case ActionTypes.Copy:
                _input.Copy();
                return ActionOutcome.Ok();
            case ActionTypes.Cut:
                _input.Cut();
                return ActionOutcome.Ok();

            // ---------------- media / system levels
            case ActionTypes.Media:
                _input.Media(action.Action ?? "toggle", action.Seconds ?? 0);
                await Task.Delay(150, ct).ConfigureAwait(false);
                return ActionOutcome.Ok("Media " + (action.Action ?? "toggle"));
            case ActionTypes.Volume:
                _input.SetVolume(action.Action ?? "set", action.Level);
                return ActionOutcome.Ok("Volume " + action.Action + (action.Level is null ? string.Empty : " " + action.Level));
            case ActionTypes.Brightness:
                if (action.Level is null) return ActionOutcome.Fail("brightness requires level (0-100).");
                _input.SetBrightness(action.Level.Value);
                return ActionOutcome.Ok("Brightness " + action.Level);
            case ActionTypes.PlayLocal:
                return await PlayLocalAsync(action, ct).ConfigureAwait(false);

            // ---------------- clipboard / files
            case ActionTypes.ClipboardSet:
                _input.SetClipboardText(ctx.Resolve(action.Text));
                return ActionOutcome.Ok();
            case ActionTypes.ClipboardGet:
                return ActionOutcome.Ok(_input.GetClipboardText());
            case ActionTypes.File:
                return await FileOperationAsync(action, ctx, ct).ConfigureAwait(false);
            case ActionTypes.OpenFile:
                return await OpenFileAsync(action, ct).ConfigureAwait(false);

            // ---------------- social / app sugar
            case ActionTypes.Like:
                return await LikeAsync(ctx, ct).ConfigureAwait(false);
            case ActionTypes.Comment:
                return await CommentAsync(action, ctx, ct).ConfigureAwait(false);
            case ActionTypes.Share:
                return await ShareAsync(action, ctx, ct).ConfigureAwait(false);
            case ActionTypes.Follow:
                return await ClickNamedAsync(new[] { "Follow" }, "Follow", ct).ConfigureAwait(false);
            case ActionTypes.Unfollow:
                return await UnfollowAsync(ct).ConfigureAwait(false);
            case ActionTypes.Subscribe:
                return await ClickNamedAsync(new[] { "Subscribe" }, "Subscribe", ct).ConfigureAwait(false);
            case ActionTypes.SendMessage:
                return await SendMessageAsync(action, ctx, ct).ConfigureAwait(false);

            // ---------------- waits
            case ActionTypes.Wait:
                var waitMs = Math.Clamp(action.Ms ?? 1000, 0, 3600000);
                await Task.Delay(waitMs, ct).ConfigureAwait(false);
                return ActionOutcome.Ok();
            case ActionTypes.WaitForText:
                if (string.IsNullOrWhiteSpace(action.Text)) return ActionOutcome.Fail("wait_for_text requires text.");
                return await WaitForStateAsync(s => s.AllText.Contains(action.Text, StringComparison.OrdinalIgnoreCase),
                    $"text '{action.Text}'", action.TimeoutMs ?? 10000, ct).ConfigureAwait(false);
            case ActionTypes.WaitForElement:
                if (string.IsNullOrWhiteSpace(action.Text)) return ActionOutcome.Fail("wait_for_element requires text.");
                return await WaitForStateAsync(s => s.InteractiveElements.Any(e => e.Name.Contains(action.Text, StringComparison.OrdinalIgnoreCase) && RoleMatches(action.Role, e.Type)),
                    $"element '{action.Text}'", action.TimeoutMs ?? 10000, ct).ConfigureAwait(false);
            case ActionTypes.WaitForUrl:
                if (string.IsNullOrWhiteSpace(action.Url)) return ActionOutcome.Fail("wait_for_url requires url (substring).");
                return await WaitForStateAsync(s => s.Url.Contains(action.Url, StringComparison.OrdinalIgnoreCase),
                    $"URL containing '{action.Url}'", action.TimeoutMs ?? 10000, ct).ConfigureAwait(false);

            // ---------------- flow control
            case ActionTypes.If:
                return await IfAsync(action, ctx, depth, ct).ConfigureAwait(false);
            case ActionTypes.Loop:
                return await LoopAsync(action, ctx, depth, ct).ConfigureAwait(false);
            case ActionTypes.ForEachElement:
                return await ForEachElementAsync(action, ctx, depth, ct).ConfigureAwait(false);
            case ActionTypes.Try:
                return await TryAsync(action, ctx, depth, ct).ConfigureAwait(false);
            case ActionTypes.Sequence:
                return await ExecuteChildrenAsync(action.Actions, ctx, depth, ct).ConfigureAwait(false);
            case ActionTypes.Parallel:
                return await ParallelAsync(action, ctx, depth, ct).ConfigureAwait(false);

            // ---------------- shell / system
            case ActionTypes.ExecuteScript:
                return await ExecuteScriptAsync(action, ctx, ct).ConfigureAwait(false);
            case ActionTypes.System:
                return await SystemAsync(action, ctx, ct).ConfigureAwait(false);
            case ActionTypes.Screenshot:
                return await ScreenshotAsync(action, ctx, ct).ConfigureAwait(false);

            // ---------------- feedback
            case ActionTypes.Speak:
                var speakText = ctx.Resolve(action.Text);
                if (string.IsNullOrWhiteSpace(speakText)) return ActionOutcome.Ok();
                if (!_speech.IsAvailable) return ActionOutcome.Skip(_speech.LastError.Length > 0 ? _speech.LastError : "TTS unavailable.");
                await _speech.SpeakAsync(speakText, ct).ConfigureAwait(false);
                return ActionOutcome.Ok(speakText);
            case ActionTypes.Notify:
                NotificationRequested?.Invoke(ctx.Resolve(action.Title ?? "ScreenAgent"), ctx.Resolve(action.Text ?? string.Empty));
                return ActionOutcome.Ok();
            case ActionTypes.Log:
                _log.Write(new LogEntry
                {
                    Level = action.Action is "warn" or "error" ? action.Action : LogLevels.Info,
                    Category = "plan",
                    Message = ctx.Resolve(action.Text ?? action.Description ?? string.Empty)
                });
                return ActionOutcome.Ok();

            // ---------------- scheduling / composition / escape hatch
            case ActionTypes.Schedule:
                return await ScheduleActionAsync(action, ctx, ct).ConfigureAwait(false);
            case ActionTypes.Custom:
                return await CustomAsync(action, ctx, ct).ConfigureAwait(false);

            default:
                return ActionOutcome.Fail($"Unsupported action type '{action.Type}'.");
        }
    }

    // ================================================================ planning / reasoning

    private async Task<ActionOutcome> DescribeScreenAsync(CancellationToken ct)
    {
        var state = await _screens.GetFreshStateAsync(ct).ConfigureAwait(false);
        return ActionOutcome.Ok(state.ToPromptText(8000));
    }

    private async Task<ActionOutcome> ReadScreenAsync(PlannedAction action, ExecutionContext ctx, CancellationToken ct)
    {
        var state = await _screens.GetFreshStateAsync(ct, action.Region).ConfigureAwait(false);
        var text = state.AllText.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            var names = state.InteractiveElements.Where(e => !string.IsNullOrWhiteSpace(e.Name)).Select(e => e.Name).Distinct().Take(25).ToList();
            text = names.Count > 0
                ? $"Active window: {state.ActiveWindow.Title}. Visible controls: " + string.Join(", ", names)
                : $"Active window: {state.ActiveWindow.Title}. No readable text was found.";
        }

        if (action.Speak == true && _speech.IsAvailable)
        {
            var spoken = text.Length > 3500 ? text[..3500] + "…" : text;
            await _speech.SpeakAsync(spoken, ct).ConfigureAwait(false);
        }

        return ActionOutcome.Ok(text);
    }

    private async Task<ActionOutcome> AskLlmAsync(PlannedAction action, ExecutionContext ctx, CancellationToken ct)
    {
        var question = ctx.Resolve(action.Question);
        if (string.IsNullOrWhiteSpace(question)) return ActionOutcome.Fail("ask_llm requires a question.");
        var state = _screens.CachedState ?? await TryGetStateAsync(ct).ConfigureAwait(false);

        if (_llm.IsConfigured)
        {
            var system = "You are ScreenAgent's reasoning helper. Answer the user's question using only the provided screen state. Be concise and concrete. If the answer is not visible, say so.";
            var user = $"QUESTION: {question}\n\nSCREEN STATE:\n{(state is null ? "(unavailable)" : state.ToPromptText(5000))}";
            var reply = await _llm.CompleteAsync(system, user, ct).ConfigureAwait(false);
            return ActionOutcome.Ok(reply.Trim());
        }

        return ActionOutcome.Ok(OfflineAnswer(question, state));
    }

    private static string OfflineAnswer(string question, ScreenState? state)
    {
        if (state is null) return "The screen state is unavailable right now.";
        var q = question.ToLowerInvariant();
        var text = state.AllText.Trim();
        if (q.Contains("summar") || q.Contains("describe") || q.Contains("what is on"))
        {
            if (string.IsNullOrWhiteSpace(text)) return $"The active window is \"{state.ActiveWindow.Title}\" and no readable text was found on screen.";
            var single = string.Join(" ", text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            return $"The active window is \"{state.ActiveWindow.Title}\". Visible content: " + (single.Length > 800 ? single[..800] + "…" : single);
        }

        if (q.Contains("which") || q.Contains("button") || q.Contains("where") || q.Contains("control"))
        {
            var words = Regex.Matches(q, @"[a-z0-9]{3,}").Select(m => m.Value).Where(w => w is not ("which" or "button" or "where" or "what" or "the" or "this" or "that" or "screen" or "click" or "opens" or "open")).ToList();
            var matches = state.InteractiveElements
                .Where(e => words.Count == 0 || words.Any(w => e.Name.Contains(w, StringComparison.OrdinalIgnoreCase)))
                .Select(e => $"{e.Type} \"{e.Name}\" at ({e.Bounds.CenterX:0},{e.Bounds.CenterY:0})")
                .Distinct().Take(12).ToList();
            return matches.Count > 0
                ? "Matching controls: " + string.Join("; ", matches)
                : "No matching control was found. Visible controls include: " + string.Join(", ", state.InteractiveElements.Where(e => e.Name.Length > 0).Select(e => e.Name).Distinct().Take(12));
        }

        if (string.IsNullOrWhiteSpace(text)) return "No readable text was found on screen.";
        var flat = string.Join(" ", text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return flat.Length > 700 ? flat[..700] + "…" : flat;
    }

    private async Task<ActionOutcome> AgentLoopActionAsync(PlannedAction action, ExecutionContext ctx, CancellationToken ct)
    {
        if (!ctx.Options.AllowAgentLoop) return ActionOutcome.Fail("Nested agent_loop is not allowed.");
        if (_agentLoop is null) return ActionOutcome.Fail("Agent loop engine is not attached.");
        var goal = ctx.Resolve(action.Goal);
        if (string.IsNullOrWhiteSpace(goal)) return ActionOutcome.Fail("agent_loop requires a goal.");
        var result = await _agentLoop.RunAsync(goal, action.MaxSteps, action.StopWhen, ct).ConfigureAwait(false);
        return result.Success ? ActionOutcome.Ok(result.Message) : ActionOutcome.Fail(result.Message);
    }

    // ================================================================ navigation

    private async Task<ActionOutcome> OpenUrlAsync(string url, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url)) return ActionOutcome.Fail("open_url requires a URL.");
        var normalized = NormalizeUrl(url);
        Process.Start(new ProcessStartInfo { FileName = normalized, UseShellExecute = true });
        await Task.Delay(350, ct).ConfigureAwait(false);
        return ActionOutcome.Ok(normalized);
    }

    private async Task<ActionOutcome> SearchAsync(string? engine, string query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query)) return ActionOutcome.Fail("search requires a query.");
        var url = BuildSearchUrl(engine, query);
        Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        await Task.Delay(350, ct).ConfigureAwait(false);
        return ActionOutcome.Ok(url);
    }

    public static string BuildSearchUrl(string? engine, string query)
    {
        var q = Uri.EscapeDataString(query.Trim());
        return (engine ?? "google").Trim().ToLowerInvariant() switch
        {
            "youtube" => "https://www.youtube.com/results?search_query=" + q,
            "x" or "twitter" => "https://x.com/search?q=" + q,
            "amazon" => "https://www.amazon.com/s?k=" + q,
            "bing" => "https://www.bing.com/search?q=" + q,
            _ => "https://www.google.com/search?q=" + q
        };
    }

    private async Task<ActionOutcome> NavigateAsync(string? history, CancellationToken ct)
    {
        switch ((history ?? string.Empty).ToLowerInvariant())
        {
            case "back":
                _input.PressKey("ALT+LEFT");
                break;
            case "forward":
                _input.PressKey("ALT+RIGHT");
                break;
            case "reload":
                _input.PressKey("F5");
                break;
            default:
                return ActionOutcome.Fail($"Unknown navigate history '{history}'.");
        }
        await Task.Delay(300, ct).ConfigureAwait(false);
        return ActionOutcome.Ok("Navigated " + history);
    }

    private async Task<ActionOutcome> OpenTabAsync(string? url, ExecutionContext ctx, CancellationToken ct)
    {
        _input.PressKey("CTRL+T");
        await Task.Delay(250, ct).ConfigureAwait(false);
        var target = ctx.Resolve(url);
        if (!string.IsNullOrWhiteSpace(target))
        {
            _input.PressKey("CTRL+L");
            await Task.Delay(120, ct).ConfigureAwait(false);
            _input.TypeText(NormalizeUrl(target));
            await Task.Delay(80, ct).ConfigureAwait(false);
            _input.PressKey("ENTER");
            await Task.Delay(350, ct).ConfigureAwait(false);
        }
        return ActionOutcome.Ok("Opened tab.");
    }

    private async Task<ActionOutcome> BookmarkAsync(PlannedAction action, ExecutionContext ctx, CancellationToken ct)
    {
        if (action.Add == false)
        {
            _input.PressKey("CTRL+SHIFT+O");
            await Task.Delay(300, ct).ConfigureAwait(false);
            return ActionOutcome.Ok("Opened bookmark manager.");
        }

        _input.PressKey("CTRL+D");
        await Task.Delay(450, ct).ConfigureAwait(false);
        var title = ctx.Resolve(action.Title);
        if (!string.IsNullOrWhiteSpace(title))
        {
            _input.TypeText(title);
            await Task.Delay(150, ct).ConfigureAwait(false);
        }
        _input.PressKey("ENTER");
        await Task.Delay(200, ct).ConfigureAwait(false);
        return ActionOutcome.Ok("Bookmarked page.");
    }

    // ================================================================ window management

    private async Task<ActionOutcome> LaunchAppAsync(PlannedAction action, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(action.Path)) return ActionOutcome.Fail("launch_app requires a path.");
        var path = Environment.ExpandEnvironmentVariables(action.Path.Trim());
        var wait = action.WaitForWindow ?? false;
        var process = _windows.LaunchApp(path, action.Args, wait);
        try
        {
            await Task.Delay(350, ct).ConfigureAwait(false);
            return ActionOutcome.Ok($"Launched {path}" + (process.Id > 0 ? $" (pid {process.Id})" : string.Empty));
        }
        finally
        {
            process.Dispose();
        }
    }

    // ================================================================ pointer

    private async Task<ActionOutcome> ClickAtAsync(PlannedAction action, ExecutionContext ctx, CancellationToken ct)
    {
        int x, y;
        if (action.X is not null && action.Y is not null)
        {
            x = action.X.Value;
            y = action.Y.Value;
        }
        else if (ctx.CurrentElement is not null)
        {
            x = (int)Math.Round(ctx.CurrentElement.Bounds.CenterX);
            y = (int)Math.Round(ctx.CurrentElement.Bounds.CenterY);
        }
        else
        {
            return ActionOutcome.Fail("click_at requires x and y (or a for_each_element target).");
        }

        _input.Click(x, y, action.Button ?? "left", action.Count ?? 1);
        await Task.Delay(120, ct).ConfigureAwait(false);
        return ActionOutcome.Ok($"Clicked ({x},{y})");
    }

    private async Task<ActionOutcome> ClickTextAsync(PlannedAction action, ExecutionContext ctx, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(action.Text) && ctx.CurrentElement is not null)
        {
            _input.Click((int)Math.Round(ctx.CurrentElement.Bounds.CenterX), (int)Math.Round(ctx.CurrentElement.Bounds.CenterY), action.Button ?? "left", action.Count ?? 1);
            await Task.Delay(120, ct).ConfigureAwait(false);
            return ActionOutcome.Ok("Clicked current element.");
        }

        var text = ctx.Resolve(action.Text).Trim();
        if (text.Length == 0) return ActionOutcome.Fail("click_text requires text.");
        var state = await _screens.GetFreshStateAsync(ct).ConfigureAwait(false);
        var near = TryGetPoint(action.Near, out var nx, out var ny) ? (nx, ny) : ((int, int)?)null;
        var element = FindElement(state, new[] { text }, action.Role, action.Index ?? 0, near, out var error);
        if (element is null) return ActionOutcome.Fail(error);

        _input.Click((int)Math.Round(element.Bounds.CenterX), (int)Math.Round(element.Bounds.CenterY), "left", 1);
        await Task.Delay(150, ct).ConfigureAwait(false);
        return ActionOutcome.Ok($"Clicked {element.Type} \"{element.Name}\"");
    }

    private async Task<ActionOutcome> ClickVisionAsync(PlannedAction action, ExecutionContext ctx, CancellationToken ct)
    {
        var description = ctx.Resolve(action.Description).Trim();
        if (description.Length == 0) return ActionOutcome.Fail("click_vision requires a description.");

        if (_llm.IsConfigured)
        {
            try
            {
                var jpeg = await _screens.CaptureJpegAsync(ct, 1280).ConfigureAwait(false);
                var reply = await _llm.CompleteVisionAsync(
                    "You locate UI elements in screenshots. Reply with JSON only.",
                    "Find this UI element and return its center as JSON in the form {\"found\": true, \"x\": 500, \"y\": 360} where x and y are normalized 0-1000 relative to the image width and height. If it is not visible return {\"found\": false}.\nElement: " + description,
                    jpeg, ct).ConfigureAwait(false);
                var json = ActionJson.ExtractJsonObject(reply);
                if (json is not null)
                {
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("found", out var found) && found.ValueKind == JsonValueKind.True &&
                        root.TryGetProperty("x", out var xe) && root.TryGetProperty("y", out var ye) &&
                        xe.TryGetDouble(out var nx) && ye.TryGetDouble(out var ny))
                    {
                        var state = _screens.CachedState;
                        var bounds = state?.ScreenBounds ?? new RectD(0, 0, NativeMethods.GetSystemMetrics(0), NativeMethods.GetSystemMetrics(1));
                        if (bounds.IsEmpty) bounds = new RectD(0, 0, NativeMethods.GetSystemMetrics(0), NativeMethods.GetSystemMetrics(1));
                        var px = (int)Math.Round(bounds.X + Math.Clamp(nx, 0, 1000) / 1000.0 * bounds.Width);
                        var py = (int)Math.Round(bounds.Y + Math.Clamp(ny, 0, 1000) / 1000.0 * bounds.Height);
                        _input.Click(px, py, "left", 1);
                        await Task.Delay(150, ct).ConfigureAwait(false);
                        return ActionOutcome.Ok($"Clicked vision target at ({px},{py})");
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested || _safety.IsKilled)
            {
                throw;
            }
            catch (Exception ex)
            {
                AddLog(ctx, LogLevels.Warn, $"click_vision failed ({ex.Message}); falling back to click_text.", "executor");
            }
        }
        else
        {
            AddLog(ctx, LogLevels.Info, "click_vision has no vision model configured; falling back to click_text.", "executor");
        }

        var fallback = new PlannedAction { Type = ActionTypes.ClickText, Text = Regex.Replace(description, @"^(?:the\s+|a\s+|an\s+)", string.Empty, RegexOptions.IgnoreCase), Role = "any" };
        return await ClickTextAsync(fallback, ctx, ct).ConfigureAwait(false);
    }

    private async Task<ActionOutcome> DragAsync(PlannedAction action, CancellationToken ct)
    {
        if (!TryGetPoint(action.From, out var fx, out var fy) || !TryGetPoint(action.To, out var tx, out var ty))
            return ActionOutcome.Fail("drag requires from and to coordinates, e.g. [x1,y1] and [x2,y2].");
        _input.Drag(fx, fy, tx, ty, action.DurationMs ?? 500, action.Button ?? "left");
        await Task.Delay(100, ct).ConfigureAwait(false);
        return ActionOutcome.Ok("Dragged.");
    }

    private async Task<ActionOutcome> ScrollAsync(PlannedAction action, ExecutionContext ctx, CancellationToken ct)
    {
        var direction = (action.Direction ?? "down").ToLowerInvariant();
        var amount = Math.Clamp(action.Amount ?? 800, 1, 100000);
        int? atX = TryGetPoint(action.At, out var ax, out var ay) ? ax : null;
        int? atY = atX.HasValue && TryGetPoint(action.At, out _, out var ay2) ? ay2 : null;
        if (action.Until?.EndOfPage == true)
        {
            var max = Math.Clamp(action.Until.MaxScrolls <= 0 ? 50 : action.Until.MaxScrolls, 1, 200);
            var previous = _screens.CachedState;
            var previousSig = previous is null ? null : Signature(previous);
            var stable = 0;
            var scrolled = 0;
            for (var i = 0; i < max; i++)
            {
                ct.ThrowIfCancellationRequested();
                _safety.ThrowIfKilled();
                _input.Scroll(direction, amount, atX, atY);
                scrolled++;
                await Task.Delay(400, ct).ConfigureAwait(false);
                var state = await TryGetStateAsync(ct).ConfigureAwait(false);
                if (state is null) break;
                var sig = Signature(state);
                if (previousSig is not null && sig == previousSig) stable++;
                else stable = 0;
                previousSig = sig;
                if (stable >= 2) break;
            }
            return ActionOutcome.Ok($"Scrolled {scrolled} time(s); reached the {(direction == "up" ? "top" : "end")} of the page.");
        }

        _input.Scroll(direction, amount, atX, atY);
        await Task.Delay(120, ct).ConfigureAwait(false);
        return ActionOutcome.Ok($"Scrolled {direction} {amount}px");
    }

    private static string Signature(ScreenState state) => state.ActiveWindow.Title + "|" + state.Url + "|" + state.AllText;

    // ================================================================ keyboard / text

    private async Task<ActionOutcome> TypeTextAsync(PlannedAction action, ExecutionContext ctx, CancellationToken ct)
    {
        var into = ctx.Resolve(action.Into)?.Trim();
        if (!string.IsNullOrWhiteSpace(into) && !into.Equals("focused", StringComparison.OrdinalIgnoreCase))
        {
            var state = await _screens.GetFreshStateAsync(ct).ConfigureAwait(false);
            var element = FindElement(state, new[] { into }, "any", 0, null, out var error);
            if (element is null) return ActionOutcome.Fail("Could not focus type target: " + error);
            _input.Click((int)Math.Round(element.Bounds.CenterX), (int)Math.Round(element.Bounds.CenterY), "left", 1);
            await Task.Delay(200, ct).ConfigureAwait(false);
        }

        var text = ctx.Resolve(action.Text);
        if (text.Length == 0) return ActionOutcome.Ok();
        _input.TypeText(text);
        await Task.Delay(120, ct).ConfigureAwait(false);
        return ActionOutcome.Ok($"Typed {text.Length} characters.");
    }

    private async Task<ActionOutcome> PressKeyAsync(PlannedAction action, CancellationToken ct)
    {
        if (action.Keys is null) return ActionOutcome.Fail("press_key requires keys.");
        var keys = action.Keys.Value;
        if (keys.ValueKind == JsonValueKind.String)
        {
            var combo = keys.GetString();
            if (string.IsNullOrWhiteSpace(combo)) return ActionOutcome.Fail("press_key keys is empty.");
            _input.PressKey(combo);
        }
        else if (keys.ValueKind == JsonValueKind.Array)
        {
            var tokens = keys.EnumerateArray().Select(e => e.ToString()).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            if (tokens.Count == 0) return ActionOutcome.Fail("press_key keys is empty.");
            _input.PressKey(tokens);
        }
        else
        {
            return ActionOutcome.Fail("press_key keys must be a string or an array.");
        }

        await Task.Delay(80, ct).ConfigureAwait(false);
        return ActionOutcome.Ok("Pressed " + KeysToString(action.Keys));
    }

    // ================================================================ media / files

    private async Task<ActionOutcome> PlayLocalAsync(PlannedAction action, CancellationToken ct)
    {
        var path = Environment.ExpandEnvironmentVariables((action.Path ?? string.Empty).Trim());
        if (path.Length == 0 || !File.Exists(path)) return ActionOutcome.Fail($"Media file not found: {path}");
        Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        await Task.Delay(300, ct).ConfigureAwait(false);
        return ActionOutcome.Ok("Playing " + path);
    }

    private async Task<ActionOutcome> FileOperationAsync(PlannedAction action, ExecutionContext ctx, CancellationToken ct)
    {
        var op = (action.Op ?? string.Empty).ToLowerInvariant();
        var path = Environment.ExpandEnvironmentVariables(ctx.Resolve(action.Path).Trim());
        var to = Environment.ExpandEnvironmentVariables(GetToPath(action).Trim());
        if (path.Length == 0 && op != "exists") return ActionOutcome.Fail("file requires a path.");

        switch (op)
        {
            case "exists":
                var exists = File.Exists(path) || Directory.Exists(path);
                return ActionOutcome.Ok(exists ? "true" : "false");
            case "open":
                if (!File.Exists(path) && !Directory.Exists(path)) return ActionOutcome.Fail($"Path not found: {path}");
                Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
                await Task.Delay(250, ct).ConfigureAwait(false);
                return ActionOutcome.Ok("Opened " + path);
            case "copy":
            case "save":
                if (string.IsNullOrWhiteSpace(to)) return ActionOutcome.Fail("file copy/save requires 'to'.");
                if (!File.Exists(path)) return ActionOutcome.Fail($"Source file not found: {path}");
                EnsureParent(to);
                File.Copy(path, to, overwrite: true);
                return ActionOutcome.Ok($"Copied to {to}");
            case "move":
            case "rename":
                if (string.IsNullOrWhiteSpace(to)) return ActionOutcome.Fail("file move/rename requires 'to'.");
                EnsureParent(to);
                if (Directory.Exists(path)) Directory.Move(path, to);
                else if (File.Exists(path)) File.Move(path, to, overwrite: true);
                else return ActionOutcome.Fail($"Source not found: {path}");
                return ActionOutcome.Ok($"Moved to {to}");
            case "delete":
                if (File.Exists(path)) File.Delete(path);
                else if (Directory.Exists(path)) Directory.Delete(path, recursive: false);
                else return ActionOutcome.Fail($"Path not found: {path}");
                return ActionOutcome.Ok("Deleted " + path);
            default:
                return ActionOutcome.Fail($"Unknown file op '{action.Op}'.");
        }
    }

    private async Task<ActionOutcome> OpenFileAsync(PlannedAction action, CancellationToken ct)
    {
        var path = Environment.ExpandEnvironmentVariables((action.Path ?? string.Empty).Trim());
        if (path.Length == 0 || (!File.Exists(path) && !Directory.Exists(path))) return ActionOutcome.Fail($"File not found: {path}");
        Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        await Task.Delay(250, ct).ConfigureAwait(false);
        return ActionOutcome.Ok("Opened " + path);
    }

    private static void EnsureParent(string file)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(file));
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
    }

    // ================================================================ shared helpers (part 1)

    private static string NormalizeUrl(string url)
    {
        url = (url ?? string.Empty).Trim();
        if (url.Length == 0) return url;
        if (Regex.IsMatch(url, @"^[a-zA-Z][a-zA-Z0-9+.\-]*:")) return url;
        return "https://" + url.TrimStart('/');
    }

    private static bool TryGetPoint(JsonElement? element, out int x, out int y)
    {
        x = 0;
        y = 0;
        if (element is null) return false;
        var e = element.Value;
        if (e.ValueKind != JsonValueKind.Array || e.GetArrayLength() < 2) return false;
        if (!TryToInt(e[0], out x) || !TryToInt(e[1], out y)) return false;
        return true;
    }

    private static bool TryToInt(JsonElement e, out int value)
    {
        value = 0;
        if (e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out value)) return true;
        if (e.ValueKind == JsonValueKind.String && int.TryParse(e.GetString(), out value)) return true;
        if (e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out var d)) { value = (int)Math.Round(d); return true; }
        return false;
    }

    private static string GetToPath(PlannedAction action)
    {
        if (action.To is null) return string.Empty;
        var e = action.To.Value;
        if (e.ValueKind == JsonValueKind.String) return e.GetString() ?? string.Empty;
        return string.Empty;
    }

    private static string GetToText(PlannedAction action)
    {
        if (action.To is null) return string.Empty;
        var e = action.To.Value;
        return e.ValueKind == JsonValueKind.String ? e.GetString() ?? string.Empty : string.Empty;
    }

    private static string? GetOptionalString(JsonElement? element)
    {
        if (element is null) return null;
        return element.Value.ValueKind == JsonValueKind.String ? element.Value.GetString() : null;
    }

    private static bool RoleMatches(string? role, string type)
    {
        var r = (role ?? string.Empty).Trim().ToLowerInvariant();
        if (r.Length == 0 || r is "any" or "like") return true;
        var t = type.ToLowerInvariant();
        return r switch
        {
            "link" => t is "hyperlink" or "link",
            "button" => t == "button",
            "checkbox" => t == "checkbox",
            "radio" or "radiobutton" => t == "radiobutton",
            "edit" or "textbox" or "input" => t == "edit",
            "menuitem" or "menu" => t == "menuitem",
            "tab" or "tabitem" => t == "tabitem",
            "listitem" => t == "listitem",
            _ => t == r
        };
    }

    private static InteractiveElement? FindElement(ScreenState state, string[] texts, string? role, int index, (int X, int Y)? near, out string error)
    {
        error = string.Empty;
        var candidates = state.InteractiveElements
            .Where(e => !string.IsNullOrWhiteSpace(e.Name) && e.Bounds.Width > 1 && e.Bounds.Height > 1)
            .Where(e => RoleMatches(role, e.Type))
            .Where(e => texts.Any(t => e.Name.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                                       (!string.IsNullOrWhiteSpace(e.Value) && e.Value.Contains(t, StringComparison.OrdinalIgnoreCase))))
            .ToList();

        // OCR fallback: text on screen that UI Automation did not expose as a control.
        if (candidates.Count == 0 && (string.IsNullOrWhiteSpace(role) || role.Equals("any", StringComparison.OrdinalIgnoreCase) || role.Equals("text", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var line in state.OcrLines.Where(l => texts.Any(t => l.Text.Contains(t, StringComparison.OrdinalIgnoreCase))))
            {
                candidates.Add(new InteractiveElement { Name = line.Text, Type = "Text", Bounds = line.Bounds, IsEnabled = true });
            }
        }

        if (candidates.Count == 0)
        {
            error = $"No {role ?? "any"} element containing \"{texts.FirstOrDefault()}\" was found on screen.";
            return null;
        }

        if (near is not null)
        {
            candidates = candidates.OrderBy(e => Math.Pow(e.Bounds.CenterX - near.Value.X, 2) + Math.Pow(e.Bounds.CenterY - near.Value.Y, 2)).ToList();
        }

        if (index < 0) index = 0;
        if (index >= candidates.Count)
        {
            error = $"Only {candidates.Count} matching element(s) found for \"{texts.FirstOrDefault()}\"; index {index} is out of range.";
            return null;
        }

        return candidates[index];
    }

    private static string EscapeJsonString(string value) => JsonSerializer.Serialize(value);
}
