using ScreenAgent.Core.Abstractions;
using ScreenAgent.Core.Models;
using ScreenAgent.Core.Services;

namespace ScreenAgent.Tests;

internal sealed class FakeLlmClient : ILlmClient
{
    public bool IsConfigured { get; set; }
    public bool IsLocal { get; set; }
    public Func<string, string, string>? Responder { get; set; }
    public Func<string, string, byte[], string>? VisionResponder { get; set; }
    public int CompleteCalls { get; private set; }
    public int VisionCalls { get; private set; }
    public List<(string System, string User)> Prompts { get; } = new();

    public Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        CompleteCalls++;
        Prompts.Add((systemPrompt, userPrompt));
        if (Responder is null) throw new InvalidOperationException("No fake LLM responder configured.");
        return Task.FromResult(Responder(systemPrompt, userPrompt));
    }

    public Task<string> CompleteVisionAsync(string systemPrompt, string userPrompt, byte[] jpegImage, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        VisionCalls++;
        if (VisionResponder is null) throw new InvalidOperationException("No fake vision responder configured.");
        return Task.FromResult(VisionResponder(systemPrompt, userPrompt, jpegImage));
    }

    public Task<string> TestConnectionAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult("fake-ok");
    }
}

internal sealed class FakeScreenStateProvider : IScreenStateProvider
{
    public ScreenState State { get; set; } = new()
    {
        ActiveWindow = new ActiveWindowInfo { Title = "Test Window", Process = "testproc" },
        Url = "https://example.test/page",
        VisibleText = "Hello visible test text",
        OcrText = "Hello visible test text",
        ScreenBounds = new RectD(0, 0, 1920, 1080)
    };

    public int FreshCalls { get; private set; }
    public int CaptureCalls { get; private set; }
    public ScreenState? CachedState => State;

    public IReadOnlyList<ScreenState> GetRecentHistory(TimeSpan window) => new[] { State };

    public Task<CaptureSnapshot> CaptureAsync(CancellationToken ct = default, RegionSpec? region = null)
    {
        ct.ThrowIfCancellationRequested();
        CaptureCalls++;
        return Task.FromResult(new CaptureSnapshot { State = State });
    }

    public Task<byte[]> CaptureJpegAsync(CancellationToken ct = default, int maxWidth = 1280)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new byte[] { 1, 2, 3 });
    }

    public Task<ScreenState> GetFreshStateAsync(CancellationToken ct = default, RegionSpec? region = null)
    {
        ct.ThrowIfCancellationRequested();
        FreshCalls++;
        return Task.FromResult(State);
    }

    public ScreenState? GetCachedOrNull() => State;
}

internal sealed class FakeSpeechService : ISpeechService
{
    public bool IsAvailable { get; set; } = true;
    public string LastError { get; set; } = string.Empty;
    public List<string> Spoken { get; } = new();

    public IReadOnlyList<string> GetVoices() => new[] { "Fake Voice" };

    public Task SpeakAsync(string text, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Spoken.Add(text);
        return Task.CompletedTask;
    }

    public void StopSpeaking() { }
}

internal sealed class FakeUserInteraction : IUserInteraction
{
    public bool ConfirmResult { get; set; } = true;
    public UserPromptChoice AskChoice { get; set; } = UserPromptChoice.Abort;
    public int ConfirmCalls { get; private set; }
    public int AskCalls { get; private set; }
    public ConfirmationRequest? LastConfirmation { get; private set; }
    public UserPromptRequest? LastPrompt { get; private set; }

    public Task<bool> ConfirmAsync(ConfirmationRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ConfirmCalls++;
        LastConfirmation = request;
        return Task.FromResult(ConfirmResult);
    }

    public Task<UserPromptChoice> AskUserAsync(UserPromptRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        AskCalls++;
        LastPrompt = request;
        return Task.FromResult(AskChoice);
    }
}

internal sealed class FakeActionRunner : IActionRunner
{
    public Func<PlannedAction, ActionOutcome>? Behavior { get; set; }
    public List<PlannedAction> Actions { get; } = new();
    public List<string> Sources { get; } = new();

    public Task<ActionOutcome> ExecuteSingleAsync(PlannedAction action, string source = "agent_loop", CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Actions.Add(action);
        Sources.Add(source);
        return Task.FromResult(Behavior?.Invoke(action) ?? ActionOutcome.Ok());
    }
}

internal sealed class FakeTimeProvider : TimeProvider
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => UtcNow;
}

/// <summary>Isolated temp-directory runtime pieces for executor/settings tests. Never touches the real desktop.</summary>
internal sealed class TestHarness : IDisposable
{
    public string Root { get; }
    public AppPaths Paths { get; }
    public LogService Log { get; }
    public SettingsService Settings { get; }
    public SafetyGuard Safety { get; }
    public FakeScreenStateProvider Screens { get; }
    public FakeSpeechService Speech { get; }
    public FakeLlmClient Llm { get; }
    public FakeUserInteraction User { get; }
    public InputService Input { get; }
    public WindowService Windows { get; }
    public ActionExecutor Executor { get; }

    public TestHarness(
        Action<AppSettings>? configure = null,
        FakeScreenStateProvider? screens = null,
        FakeSpeechService? speech = null,
        FakeLlmClient? llm = null,
        FakeUserInteraction? user = null)
    {
        Root = Path.Combine(Path.GetTempPath(), "ScreenAgent.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        Paths = new AppPaths(Root);
        Paths.EnsureCreated();
        Log = new LogService(Paths.LogsDirectory);
        Settings = new SettingsService(Root);
        if (configure is not null)
        {
            var updated = Settings.Current.Clone();
            configure(updated);
            Settings.Save(updated);
        }

        Safety = new SafetyGuard(Settings);
        Screens = screens ?? new FakeScreenStateProvider();
        Speech = speech ?? new FakeSpeechService();
        Llm = llm ?? new FakeLlmClient { IsConfigured = false };
        User = user ?? new FakeUserInteraction();
        Input = new InputService();
        Windows = new WindowService(Input);
        Executor = new ActionExecutor(Settings, Safety, Screens, Input, Windows, Speech, Llm, Log, User);
    }

    public string LogText
    {
        get
        {
            try
            {
                return string.Join("\n", Directory.GetFiles(Paths.LogsDirectory, "*.log").Select(File.ReadAllText));
            }
            catch
            {
                return string.Empty;
            }
        }
    }

    public void Dispose()
    {
        try { Safety.Dispose(); } catch { }
        try { Log.Dispose(); } catch { }
        try { Directory.Delete(Root, recursive: true); } catch { }
    }
}
