using ScreenAgent.Core.Abstractions;
using ScreenAgent.Core.Models;

namespace ScreenAgent.Core.Services;

/// <summary>Composition root for the ScreenAgent core. The WPF app and tests share this wiring.</summary>
public sealed class AgentRuntime : IDisposable
{
    public AppPaths Paths { get; }
    public LogService Log { get; }
    public SettingsService Settings { get; }
    public SafetyGuard Safety { get; }
    public OpenAiCompatibleClient Llm { get; }
    public CaptureService Capture { get; }
    public OcrService Ocr { get; }
    public UiAutomationService Uia { get; }
    public ScreenReaderService Screens { get; }
    public InputService Input { get; }
    public WindowService Windows { get; }
    public SpeechService Speech { get; }
    public VoiceService Voice { get; }
    public OfflineCommandParser Parser { get; }
    public CommandEnhancer Enhancer { get; }
    public ActionExecutor Executor { get; }
    public AgentLoopEngine AgentLoop { get; }
    public SchedulerService Scheduler { get; }
    public AutoScrollService AutoScroll { get; }

    public AgentRuntime(IUserInteraction userInteraction, string? rootDirectory = null, TimeProvider? timeProvider = null)
    {
        Paths = new AppPaths(rootDirectory);
        Paths.EnsureCreated();
        Log = new LogService(Paths.LogsDirectory);
        Settings = new SettingsService(Paths.RootDirectory);
        Safety = new SafetyGuard(Settings);
        Llm = new OpenAiCompatibleClient(Settings);
        Capture = new CaptureService();
        Ocr = new OcrService();
        Uia = new UiAutomationService();
        Screens = new ScreenReaderService(Capture, Ocr, Uia, Log, Settings);
        Input = new InputService();
        Windows = new WindowService(Input);
        Speech = new SpeechService(Settings);
        Voice = new VoiceService(Settings, Log, Paths);
        Parser = new OfflineCommandParser();
        Enhancer = new CommandEnhancer(Llm, Screens, Log, Parser);
        Executor = new ActionExecutor(Settings, Safety, Screens, Input, Windows, Speech, Llm, Log, userInteraction);
        AgentLoop = new AgentLoopEngine(Executor, Llm, Screens, Safety, Settings, Log);
        Executor.AttachAgentLoop(AgentLoop);

        Scheduler = new SchedulerService(Paths, Log, Safety, timeProvider);
        Scheduler.AttachExecutor((plan, ct) => Executor.ExecutePlanAsync(plan, new ExecutionOptions { Source = "scheduler" }, ct));
        Executor.AttachScheduler(Scheduler);
        Scheduler.Load();
        AutoScroll = new AutoScrollService(Input, Screens, Safety, Settings, Log);
    }

    public Task<bool> InitializeVoiceAsync() => Voice.InitializeAsync();

    public void Dispose()
    {
        AutoScroll.Dispose();
        Scheduler.Dispose();
        Screens.Dispose();
        Voice.Dispose();
        Speech.Dispose();
        Llm.Dispose();
        Safety.Dispose();
    }
}
