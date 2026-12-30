using System.Windows.Media.Imaging;
using ScreenAgent.Core.Models;
using ScreenAgent.Core.Services;

namespace ScreenAgent.App.ViewModels;

public sealed class ElementRow
{
    public string Name { get; init; } = string.Empty;
    public string Type { get; init; } = string.Empty;
    public string Bounds { get; init; } = string.Empty;
    public string Enabled { get; init; } = string.Empty;
}

public sealed class JobRow : ObservableObject
{
    private string _countdown = string.Empty;
    public string Id { get; init; } = string.Empty;
    public string Summary { get; init; } = string.Empty;
    public string DueLocal { get; init; } = string.Empty;
    public string Repeat { get; init; } = string.Empty;
    public DateTimeOffset DueTimeUtc { get; init; }
    public string Countdown { get => _countdown; set => SetProperty(ref _countdown, value); }

    public void UpdateCountdown(DateTimeOffset now, string? runningJobId)
    {
        if (Id == runningJobId) { Countdown = "running now…"; return; }
        var remaining = DueTimeUtc - now;
        if (remaining <= TimeSpan.Zero) { Countdown = "due now"; return; }
        Countdown = remaining.TotalDays >= 1
            ? $"in {(int)remaining.TotalDays}d {remaining.Hours:00}:{remaining.Minutes:00}:{remaining.Seconds:00}"
            : $"in {remaining.Hours:00}:{remaining.Minutes:00}:{remaining.Seconds:00}";
    }
}

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly AgentRuntime _rt;
    private readonly Dispatcher _dispatcher;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _timer;
    private bool _disposed;

    private bool _captureEnabled;
    private bool _busy;
    private bool _isMicListening;
    private bool _isKilled;
    private string _thumbnailStatus = "Capture is off.";
    private BitmapSource? _thumbnail;
    private string _ocrText = "Capture is off. Turn on capture to read the screen.";
    private string _visibleTextPreview = string.Empty;
    private string _activeWindowText = "No capture yet.";
    private string _liveUrl = string.Empty;
    private ObservableCollection<ElementRow> _elements = new();
    private string _commandText = string.Empty;
    private string _partialTranscript = string.Empty;
    private string _rawCommand = string.Empty;
    private string _planJson = string.Empty;
    private string _executionSummary = string.Empty;
    private ObservableCollection<string> _logLines = new();
    private ObservableCollection<JobRow> _jobs = new();
    private JobRow? _selectedJob;
    private string _scheduleCommandText = string.Empty;
    private double _scheduleDelaySeconds = 60;
    private string _scheduleStatus = "Schedule a command to run later or on a recurring interval.";
    private string _activeJobText = "Idle";
    private string _activeJobId = string.Empty;
    private string _captureStatus = "Capture: Off";
    private string _micStatus = "Mic: Idle";
    private string _apiStatus = "API: Offline parser";
    private string _dryRunBadge = "LIVE";
    private string _micButtonText = "🎤 Start voice";
    private string _autoScrollStatus = "Auto-scroll: Off";
    private string _autoScrollButtonText = "Auto-scroll";

    public SettingsViewModel Settings { get; } = new();

    public ICommand ToggleCaptureCommand { get; }
    public ICommand SendCommand { get; }
    public ICommand MicCommand { get; }
    public ICommand KillCommand { get; }
    public ICommand ResetKillCommand { get; }
    public ICommand ReadScreenCommand { get; }
    public ICommand CancelJobCommand { get; }
    public ICommand RescheduleJobCommand { get; }
    public ICommand RefreshJobsCommand { get; }
    public ICommand AutoScrollCommand { get; }

    public event Action? HotkeysReloadRequested;

    public MainViewModel(AgentRuntime runtime, Dispatcher dispatcher)
    {
        _rt = runtime;
        _dispatcher = dispatcher;

        ToggleCaptureCommand = new RelayCommand(_ => ToggleCapture());
        SendCommand = new AsyncRelayCommand(_ => SubmitAsync(CommandText, "text"));
        MicCommand = new AsyncRelayCommand(_ => ToggleMicAsync());
        KillCommand = new RelayCommand(_ => ActivateKillSwitch());
        ResetKillCommand = new RelayCommand(_ => ResetKillSwitch());
        ReadScreenCommand = new AsyncRelayCommand(_ => ReadScreenAloudAsync());
        CancelJobCommand = new AsyncRelayCommand(_ => CancelSelectedJobAsync(), _ => SelectedJob is not null);
        RescheduleJobCommand = new AsyncRelayCommand(_ => RescheduleSelectedJobAsync(), _ => SelectedJob is not null);
        RefreshJobsCommand = new RelayCommand(_ => RefreshJobs());
        AutoScrollCommand = new RelayCommand(_ => ToggleAutoScroll());

        _rt.Log.EntryAdded += OnLogEntry;
        _rt.Screens.FrameReady += OnFrameReady;
        _rt.Screens.CaptureError += OnCaptureError;
        _rt.Voice.PartialResult += OnVoicePartial;
        _rt.Voice.FinalResult += OnVoiceFinal;
        _rt.Voice.ListeningChanged += OnVoiceListeningChanged;
        _rt.Voice.Error += OnVoiceError;
        _rt.Scheduler.JobsChanged += OnJobsChanged;
        _rt.Scheduler.JobStarted += OnJobStarted;
        _rt.Scheduler.JobCompleted += OnJobCompleted;
        _rt.AutoScroll.StatusChanged += OnAutoScrollStatus;

        LoadSettingsForm();
        AddUiLog("ScreenAgent ready. Type a command or use the microphone. Ctrl+Alt+Q is the kill switch.");

        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => UpdateCountdowns();
        _timer.Start();
    }

    // ---------------- bound state

    public bool CaptureEnabled { get => _captureEnabled; private set { if (SetProperty(ref _captureEnabled, value)) OnPropertyChanged(nameof(CaptureButtonText)); } }
    public string CaptureButtonText => CaptureEnabled ? "Stop live capture" : "Start live capture";
    public string ThumbnailStatus { get => _thumbnailStatus; private set => SetProperty(ref _thumbnailStatus, value); }
    public BitmapSource? Thumbnail { get => _thumbnail; private set => SetProperty(ref _thumbnail, value); }
    public string OcrText { get => _ocrText; private set => SetProperty(ref _ocrText, value); }
    public string VisibleTextPreview { get => _visibleTextPreview; private set => SetProperty(ref _visibleTextPreview, value); }
    public string ActiveWindowText { get => _activeWindowText; private set => SetProperty(ref _activeWindowText, value); }
    public string LiveUrl { get => _liveUrl; private set => SetProperty(ref _liveUrl, value); }
    public ObservableCollection<ElementRow> Elements { get => _elements; private set => SetProperty(ref _elements, value); }

    public bool Busy
    {
        get => _busy;
        private set
        {
            if (!SetProperty(ref _busy, value)) return;
            OnPropertyChanged(nameof(CanSubmit));
            OnPropertyChanged(nameof(BusyText));
        }
    }

    public bool CanSubmit => !Busy;
    public string BusyText => Busy ? "Working…" : "Ready";
    public string CommandText { get => _commandText; set => SetProperty(ref _commandText, value); }
    public string PartialTranscript { get => _partialTranscript; private set { if (SetProperty(ref _partialTranscript, value)) OnPropertyChanged(nameof(HasPartialTranscript)); } }
    public bool HasPartialTranscript => !string.IsNullOrWhiteSpace(PartialTranscript);
    public string RawCommand { get => _rawCommand; private set => SetProperty(ref _rawCommand, value); }
    public string PlanJson { get => _planJson; private set => SetProperty(ref _planJson, value); }
    public string ExecutionSummary { get => _executionSummary; private set => SetProperty(ref _executionSummary, value); }
    public ObservableCollection<string> LogLines { get => _logLines; private set => SetProperty(ref _logLines, value); }
    public ObservableCollection<JobRow> Jobs { get => _jobs; private set => SetProperty(ref _jobs, value); }

    public JobRow? SelectedJob
    {
        get => _selectedJob;
        set
        {
            if (!SetProperty(ref _selectedJob, value)) return;
            (CancelJobCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            (RescheduleJobCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        }
    }

    public string ScheduleCommandText { get => _scheduleCommandText; set => SetProperty(ref _scheduleCommandText, value); }
    public double ScheduleDelaySeconds { get => _scheduleDelaySeconds; set => SetProperty(ref _scheduleDelaySeconds, value); }
    public string ScheduleStatus { get => _scheduleStatus; private set => SetProperty(ref _scheduleStatus, value); }
    public string ActiveJobText { get => _activeJobText; private set => SetProperty(ref _activeJobText, value); }

    public string CaptureStatus { get => _captureStatus; private set => SetProperty(ref _captureStatus, value); }
    public string MicStatus { get => _micStatus; private set => SetProperty(ref _micStatus, value); }
    public string ApiStatus { get => _apiStatus; private set => SetProperty(ref _apiStatus, value); }
    public string DryRunBadge { get => _dryRunBadge; private set => SetProperty(ref _dryRunBadge, value); }
    public bool IsKilled { get => _isKilled; private set { if (SetProperty(ref _isKilled, value)) OnPropertyChanged(nameof(KillBannerVisibility)); } }
    public Visibility KillBannerVisibility => IsKilled ? Visibility.Visible : Visibility.Collapsed;
    public string MicButtonText { get => _micButtonText; private set => SetProperty(ref _micButtonText, value); }
    public bool IsMicListening { get => _isMicListening; private set => SetProperty(ref _isMicListening, value); }
    public string AutoScrollStatus { get => _autoScrollStatus; private set => SetProperty(ref _autoScrollStatus, value); }
    public string AutoScrollButtonText { get => _autoScrollButtonText; private set => SetProperty(ref _autoScrollButtonText, value); }
    public string DataDirectory => _rt.Paths.RootDirectory;
    public string LogFile => _rt.Log.CurrentLogFile;
    public bool SpeechAvailable => _rt.Speech.IsAvailable;

    public async Task InitializeAsync()
    {
        RefreshStatus();
        RefreshJobs();
        if (_rt.Settings.Current.StartCaptureOnLaunch) ToggleCapture(forceOn: true);

        var voiceReady = await _rt.InitializeVoiceAsync();
        await _dispatcher.InvokeAsync(() =>
        {
            MicStatus = voiceReady ? "Mic: ready (hotkey " + _rt.Settings.Current.Hotkeys.VoiceHotkey + ")" : "Mic: unavailable";
            if (!voiceReady) AddUiLog("Voice: " + _rt.Voice.AvailabilityMessage);
            RefreshStatus();
        });
    }

    // ---------------- live screen

    private void ToggleCapture(bool? forceOn = null)
    {
        var turnOn = forceOn ?? !CaptureEnabled;
        if (turnOn)
        {
            _rt.Screens.StartContinuous();
            CaptureEnabled = true;
            ThumbnailStatus = "Capturing…";
        }
        else
        {
            _rt.Screens.StopContinuous();
            CaptureEnabled = false;
            ThumbnailStatus = Thumbnail is null ? "Capture is off." : "Capture paused (last frame shown).";
        }
        RefreshStatus();
    }

    private void OnFrameReady(CaptureSnapshot snapshot)
    {
        var rows = new List<ElementRow>();
        foreach (var e in snapshot.State.InteractiveElements.Take(120))
        {
            rows.Add(new ElementRow
            {
                Name = e.Name.Length > 90 ? e.Name[..90] + "…" : e.Name,
                Type = e.Type,
                Bounds = $"{(int)e.Bounds.X},{(int)e.Bounds.Y} {(int)e.Bounds.Width}×{(int)e.Bounds.Height}",
                Enabled = e.IsEnabled ? "yes" : "no"
            });
        }

        var state = snapshot.State;
        var thumb = snapshot.Thumbnail;
        _dispatcher.BeginInvoke(() =>
        {
            if (!CaptureEnabled) return;
            Thumbnail = thumb;
            ThumbnailStatus = $"Last frame: {state.CapturedAtUtc.ToLocalTime():HH:mm:ss} · {state.ScreenBounds.Width:0}×{state.ScreenBounds.Height:0} · " +
                              $"{state.InteractiveElements.Count} controls · {state.OcrLines.Count} OCR lines";
            OcrText = string.IsNullOrWhiteSpace(state.OcrText) ? "(No OCR text detected in this frame.)" : state.OcrText;
            VisibleTextPreview = string.IsNullOrWhiteSpace(state.VisibleText) ? "(No visible text detected.)" : state.VisibleText;
            ActiveWindowText = $"Active window: \"{state.ActiveWindow.Title}\" ({state.ActiveWindow.Process})";
            LiveUrl = string.IsNullOrWhiteSpace(state.Url) ? "URL: (not exposed by this window)" : "URL: " + state.Url;
            Elements = new ObservableCollection<ElementRow>(rows);
            if (state.Warnings.Count > 0) ThumbnailStatus += " · " + state.Warnings[0];
        });
    }

    private void OnCaptureError(string message) => _dispatcher.BeginInvoke(() => AddUiLog("Capture: " + message));

    // ---------------- command pipeline

    public async Task SubmitAsync(string raw, string source)
    {
        raw = (raw ?? string.Empty).Trim();
        if (raw.Length == 0) return;
        if (Busy)
        {
            AddUiLog("A command is already running. Wait for it to finish or press the kill switch.");
            return;
        }
        if (_rt.Safety.IsKilled)
        {
            AddUiLog("Kill switch is active. Click 'Reset kill switch' before running new commands.");
            return;
        }

        Busy = true;
        RawCommand = raw;
        PlanJson = string.Empty;
        ExecutionSummary = "Enhancing command…";
        AddUiLog($"> [{source}] {raw}");
        if (source == "text") CommandText = string.Empty;

        try
        {
            var plan = await _rt.Enhancer.EnhanceAsync(raw, _lifetime.Token);
            PlanJson = ActionJson.Serialize(plan);
            ExecutionSummary = plan.Explanation;

            if (plan.Schedule is not null)
            {
                var job = await _rt.Scheduler.ScheduleAsync(plan, _lifetime.Token);
                var when = job.DueTimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
                var repeat = job.Repeat is not null ? $" (repeats every {job.Repeat.EverySeconds:0}s)" : string.Empty;
                AddUiLog($"Scheduled: {job.Summary} at {when}{repeat}.");
                ExecutionSummary = $"Scheduled for {when}{repeat}.";
                await SpeakSafeAsync($"Scheduled: {plan.Explanation}", _lifetime.Token);
            }
            else
            {
                var result = await _rt.Executor.ExecutePlanAsync(plan, new ExecutionOptions { Source = source }, _lifetime.Token);
                ExecutionSummary = result.Message + (string.IsNullOrWhiteSpace(result.Output) ? string.Empty : $" Output: {Shorten(result.Output, 300)}");
                AddUiLog(result.Message);
            }
        }
        catch (OperationCanceledException)
        {
            AddUiLog("Command cancelled.");
            ExecutionSummary = "Cancelled.";
        }
        catch (Exception ex)
        {
            AddUiLog("Command error: " + ex.Message);
            ExecutionSummary = "Error: " + ex.Message;
            _rt.Log.Error("Command pipeline error: " + ex.Message, "command");
        }
        finally
        {
            Busy = false;
            RefreshStatus();
        }
    }

    // ---------------- voice

    private async Task ToggleMicAsync()
    {
        if (IsMicListening)
        {
            await _rt.Voice.StopListeningAsync();
            return;
        }

        if (!_rt.Voice.IsAvailable)
        {
            var ready = await _rt.InitializeVoiceAsync();
            if (!ready)
            {
                AddUiLog("Voice: " + _rt.Voice.AvailabilityMessage);
                MicStatus = "Mic: unavailable";
                return;
            }
        }

        CommandText = string.Empty;
        PartialTranscript = string.Empty;
        _rt.Voice.StartListening();
    }

    private void OnVoicePartial(string text) => _dispatcher.BeginInvoke(() =>
    {
        if (!IsMicListening) return;
        PartialTranscript = text;
        CommandText = text;
    });

    private void OnVoiceFinal(string text) => _dispatcher.BeginInvoke(async () =>
    {
        PartialTranscript = string.Empty;
        CommandText = text;
        if (string.IsNullOrWhiteSpace(text))
        {
            AddUiLog("Voice: no speech was recognised.");
            return;
        }
        AddUiLog("Voice recognised: " + text);
        await SubmitAsync(text, "voice");
    });

    private void OnVoiceListeningChanged(bool listening) => _dispatcher.BeginInvoke(() =>
    {
        IsMicListening = listening;
        MicButtonText = listening ? "⏹ Stop & send" : "🎤 Start voice";
        MicStatus = listening ? "Mic: listening…" : _rt.Voice.IsAvailable ? "Mic: ready" : "Mic: unavailable";
    });

    private void OnVoiceError(string message) => _dispatcher.BeginInvoke(() => AddUiLog("Mic: " + message));

    // ---------------- read aloud / auto-scroll

    public async Task ReadScreenAloudAsync()
    {
        if (!_rt.Speech.IsAvailable)
        {
            AddUiLog(_rt.Speech.LastError.Length > 0 ? _rt.Speech.LastError : "Text-to-speech is unavailable.");
            return;
        }

        try
        {
            AddUiLog("Reading the screen aloud…");
            var state = await _rt.Screens.GetFreshStateAsync(_lifetime.Token);
            var text = state.AllText.Trim();
            if (string.IsNullOrWhiteSpace(text))
                text = $"The active window is {state.ActiveWindow.Title}. No readable text was found, but there are {state.InteractiveElements.Count} visible controls.";
            await _rt.Speech.SpeakAsync(text, _lifetime.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AddUiLog("Read aloud failed: " + ex.Message);
        }
    }

    private void ToggleAutoScroll()
    {
        if (_rt.AutoScroll.IsRunning) _rt.AutoScroll.Stop();
        else
        {
            if (_rt.Safety.IsKilled) { AddUiLog("Kill switch is active. Reset it before auto-scrolling."); return; }
            _rt.AutoScroll.Start();
        }
    }

    private void OnAutoScrollStatus(string status) => _dispatcher.BeginInvoke(() =>
    {
        AutoScrollStatus = status;
        AutoScrollButtonText = _rt.AutoScroll.IsRunning ? "Stop auto-scroll" : "Auto-scroll";
    });

    // ---------------- kill switch

    public void ActivateKillSwitch()
    {
        if (_rt.Safety.IsKilled) return;
        _rt.Safety.Kill();
        _rt.Speech.StopSpeaking();
        IsKilled = true;
        _dispatcher.BeginInvoke(() =>
        {
            AddUiLog("KILL SWITCH ACTIVATED — current plan aborted, automation stopped, pending schedules cleared.");
            RefreshStatus();
            RefreshJobs();
        });
    }

    public void ResetKillSwitch()
    {
        if (!_rt.Safety.IsKilled) return;
        _rt.Safety.ResetKill();
        IsKilled = false;
        AddUiLog("Kill switch reset. Automation is enabled again. Previously scheduled jobs were cleared by the kill switch.");
        RefreshStatus();
    }

    // ---------------- scheduler

    private void OnJobsChanged() => _dispatcher.BeginInvoke(RefreshJobs);

    private void OnJobStarted(ScheduledJob job) => _dispatcher.BeginInvoke(() =>
    {
        _activeJobId = job.Id;
        ActiveJobText = "Running: " + job.Summary;
        AddUiLog($"Scheduler: starting \"{job.Summary}\".");
        UpdateCountdowns();
        _ = SpeakSafeAsync(job.Summary, _lifetime.Token);
    });

    private void OnJobCompleted(ScheduledJob job, PlanExecutionResult result) => _dispatcher.BeginInvoke(() =>
    {
        if (_activeJobId == job.Id) _activeJobId = string.Empty;
        ActiveJobText = "Idle";
        AddUiLog($"Scheduler: \"{job.Summary}\" finished — {(result.Success ? "success" : result.Cancelled ? "cancelled" : "failed: " + result.Message)}");
        RefreshJobs();
    });

    private void RefreshJobs()
    {
        var list = _rt.Scheduler.GetJobs();
        var rows = list.Select(j => new JobRow
        {
            Id = j.Id,
            Summary = j.Summary,
            DueLocal = j.DueTimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
            Repeat = j.Repeat is { EverySeconds: > 0 } r ? $"every {r.EverySeconds:0}s" : "one-shot",
            DueTimeUtc = j.DueTimeUtc
        }).ToList();
        Jobs = new ObservableCollection<JobRow>(rows);
        SelectedJob = null;
        UpdateCountdowns();
    }

    private void UpdateCountdowns()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var job in Jobs) job.UpdateCountdown(now, string.IsNullOrEmpty(_activeJobId) ? null : _activeJobId);
        if (Jobs.Count == 0 && string.IsNullOrEmpty(_activeJobId)) ActiveJobText = "Idle";
    }

    private async Task CancelSelectedJobAsync()
    {
        var job = SelectedJob;
        if (job is null) return;
        var cancelled = await _rt.Scheduler.CancelAsync(job.Id);
        ScheduleStatus = cancelled ? "Cancelled scheduled job." : "Job was no longer pending.";
        RefreshJobs();
    }

    private async Task RescheduleSelectedJobAsync()
    {
        var job = SelectedJob;
        if (job is null) return;
        var delay = Math.Max(1, ScheduleDelaySeconds);
        var updated = await _rt.Scheduler.RescheduleAsync(job.Id, delay);
        ScheduleStatus = updated ? $"Rescheduled \"{job.Summary}\" to run in {delay:0} seconds." : "Job was no longer pending.";
        RefreshJobs();
    }

    public async Task AddScheduledAsync()
    {
        var command = (ScheduleCommandText ?? string.Empty).Trim();
        if (command.Length == 0)
        {
            ScheduleStatus = "Enter a command to schedule.";
            return;
        }

        var raw = System.Text.RegularExpressions.Regex.IsMatch(command, @"^(?:in|after|at|every|every\s+day)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            ? command
            : $"in {Math.Max(1, (int)Math.Round(ScheduleDelaySeconds))} seconds {command}";
        ScheduleCommandText = string.Empty;
        ScheduleStatus = "Scheduling…";
        await SubmitAsync(raw, "scheduler");
        ScheduleStatus = $"Submitted: {raw}. See the countdown list for confirmation.";
    }

    // ---------------- settings

    public void LoadSettingsForm()
    {
        Settings.ApplyFrom(_rt.Settings.Current, _rt.Speech.GetVoices(), _rt.Settings.HasApiKey);
        RefreshStatus();
    }

    public void ApplyProviderPreset()
    {
        if (Settings.ApplyProviderPreset()) Settings.TestResult = "Provider defaults filled in. Review and click Save.";
    }

    public Task SaveSettingsAsync(string? newApiKey, bool clearApiKey)
    {
        try
        {
            var updated = _rt.Settings.Current.Clone();
            Settings.ApplyTo(updated);
            if (clearApiKey)
            {
                updated.ApiKey = string.Empty;
                _rt.Settings.Save(updated, clearApiKey: true);
            }
            else
            {
                updated.ApiKey = string.IsNullOrWhiteSpace(newApiKey) ? string.Empty : newApiKey.Trim();
                _rt.Settings.Save(updated);
            }

            LoadSettingsForm();
            Settings.TestResult = "Settings saved.";
            AddUiLog("Settings saved to " + _rt.Settings.SettingsFile);
            HotkeysReloadRequested?.Invoke();
            RefreshStatus();
            _ = _rt.InitializeVoiceAsync().ContinueWith(t => _dispatcher.BeginInvoke(() =>
            {
                MicStatus = t.Result ? "Mic: ready" : "Mic: unavailable";
                if (!t.Result) AddUiLog("Voice: " + _rt.Voice.AvailabilityMessage);
            }), TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            Settings.TestResult = "Could not save settings: " + ex.Message;
        }
        return Task.CompletedTask;
    }

    public async Task TestConnectionAsync()
    {
        Settings.TestResult = "Testing connection…";
        try
        {
            var reply = await _rt.Llm.TestConnectionAsync(_lifetime.Token);
            Settings.TestResult = "Connected successfully. Model replied: " + Shorten(reply, 120);
            AddUiLog("LLM connection test succeeded: " + Shorten(reply, 120));
        }
        catch (Exception ex)
        {
            Settings.TestResult = "Connection failed: " + ex.Message;
            AddUiLog("LLM connection test failed: " + ex.Message);
        }
        RefreshStatus();
    }

    // ---------------- logging / status helpers

    private void OnLogEntry(LogEntry entry)
    {
        if (_disposed) return;
        _dispatcher.BeginInvoke(() => AppendLog(entry.ToDisplayString()));
    }

    private void AddUiLog(string message)
    {
        if (_dispatcher.CheckAccess()) AppendLog($"[{DateTime.Now:HH:mm:ss}] {message}");
        else _dispatcher.BeginInvoke(() => AppendLog($"[{DateTime.Now:HH:mm:ss}] {message}"));
    }

    private void AppendLog(string line)
    {
        if (LogLines.Count > 700) while (LogLines.Count > 550) LogLines.RemoveAt(0);
        LogLines.Add(line);
        if (LogLines.Count > 0) OnPropertyChanged(nameof(LogLines));
    }

    private void RefreshStatus()
    {
        CaptureStatus = CaptureEnabled ? $"Capture: On ({_rt.Settings.Current.CaptureIntervalSeconds:0.#}s)" : "Capture: Off";
        if (!IsMicListening)
            MicStatus = _rt.Voice.IsAvailable ? "Mic: ready" : "Mic: unavailable";
        ApiStatus = "API: " + _rt.Llm.ProviderLabel;
        DryRunBadge = _rt.Settings.Current.DryRun ? "DRY-RUN" : "LIVE";
        IsKilled = _rt.Safety.IsKilled;
        OnPropertyChanged(nameof(DataDirectory));
        OnPropertyChanged(nameof(LogFile));
        OnPropertyChanged(nameof(SpeechAvailable));
        OnPropertyChanged(nameof(CanSubmit));
    }

    private async Task SpeakSafeAsync(string text, CancellationToken ct)
    {
        if (!_rt.Speech.IsAvailable || string.IsNullOrWhiteSpace(text)) return;
        try { await _rt.Speech.SpeakAsync(text, ct); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _rt.Log.Warn("TTS failed: " + ex.Message, "speech"); }
    }

    private static string Shorten(string value, int max)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var flat = string.Join(" ", value.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return flat.Length <= max ? flat : flat[..max] + "…";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _rt.Log.EntryAdded -= OnLogEntry;
        _rt.Screens.FrameReady -= OnFrameReady;
        _rt.Screens.CaptureError -= OnCaptureError;
        _rt.Voice.PartialResult -= OnVoicePartial;
        _rt.Voice.FinalResult -= OnVoiceFinal;
        _rt.Voice.ListeningChanged -= OnVoiceListeningChanged;
        _rt.Voice.Error -= OnVoiceError;
        _rt.Scheduler.JobsChanged -= OnJobsChanged;
        _rt.Scheduler.JobStarted -= OnJobStarted;
        _rt.Scheduler.JobCompleted -= OnJobCompleted;
        _rt.AutoScroll.StatusChanged -= OnAutoScrollStatus;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
