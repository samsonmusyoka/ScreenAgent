using ScreenAgent.Core.Models;

namespace ScreenAgent.Core.Abstractions;

public interface IScreenStateProvider
{
    ScreenState? CachedState { get; }
    IReadOnlyList<ScreenState> GetRecentHistory(TimeSpan window);
    Task<CaptureSnapshot> CaptureAsync(CancellationToken ct = default, RegionSpec? region = null);
    Task<byte[]> CaptureJpegAsync(CancellationToken ct = default, int maxWidth = 1280);
    Task<ScreenState> GetFreshStateAsync(CancellationToken ct = default, RegionSpec? region = null);
    ScreenState? GetCachedOrNull();
}

public interface ISpeechService
{
    bool IsAvailable { get; }
    string LastError { get; }
    IReadOnlyList<string> GetVoices();
    Task SpeakAsync(string text, CancellationToken ct = default);
    void StopSpeaking();
}

public interface IUserInteraction
{
    Task<bool> ConfirmAsync(ConfirmationRequest request, CancellationToken ct = default);
    Task<UserPromptChoice> AskUserAsync(UserPromptRequest request, CancellationToken ct = default);
}

public interface ILlmClient
{
    bool IsConfigured { get; }
    bool IsLocal { get; }
    Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default);
    Task<string> CompleteVisionAsync(string systemPrompt, string userPrompt, byte[] jpegImage, CancellationToken ct = default);
    Task<string> TestConnectionAsync(CancellationToken ct = default);
}

public interface IActionRunner
{
    Task<ActionOutcome> ExecuteSingleAsync(PlannedAction action, string source = "agent_loop", CancellationToken ct = default);
}

public interface IScheduler
{
    Task<ScheduledJob> ScheduleAsync(ActionPlan plan, CancellationToken ct = default);
    Task<bool> CancelAsync(string jobId);
    IReadOnlyList<ScheduledJob> GetJobs();
}

public interface IAgentEventHandler
{
    event Action<string, string>? NotificationRequested;
}
