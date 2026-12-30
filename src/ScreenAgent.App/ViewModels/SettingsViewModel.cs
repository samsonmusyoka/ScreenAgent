using ScreenAgent.Core.Models;

namespace ScreenAgent.App.ViewModels;

public sealed class SettingsViewModel : ObservableObject
{
    public const string DefaultVoiceLabel = "(System default)";

    private string _providerPreset = "OpenAI";
    private string _baseUrl = "https://api.openai.com/v1";
    private string _model = "gpt-4o-mini";
    private string _visionModel = "gpt-4o-mini";
    private double _temperature = 0.1;
    private string _ocrLanguage = "auto";
    private double _captureIntervalSeconds = 2.0;
    private bool _dryRun;
    private bool _requireConfirmation = true;
    private int _agentLoopMaxSteps = 12;
    private string _sttEngine = "vosk";
    private string _voskModelPath = string.Empty;
    private string _ttsVoice = DefaultVoiceLabel;
    private int _ttsRate;
    private string _voiceHotkey = "Ctrl+Alt+Space";
    private string _readAloudHotkey = "Ctrl+Alt+R";
    private bool _startCaptureOnLaunch = true;
    private string _apiKeyStatus = "No API key saved. Offline rule parser is active.";
    private string _testResult = string.Empty;
    private string _rateLimitsText = string.Empty;
    private bool _loading;

    public ObservableCollection<string> ProviderPresets { get; } = new() { "OpenAI", "OpenRouter", "Groq", "Ollama (local)", "LM Studio (local)", "Custom" };
    public ObservableCollection<string> TtsVoices { get; } = new();
    public ObservableCollection<string> SttEngines { get; } = new() { "vosk", "none" };

    public string ProviderPreset { get => _providerPreset; set => SetProperty(ref _providerPreset, value); }
    public string BaseUrl { get => _baseUrl; set => SetProperty(ref _baseUrl, value); }
    public string Model { get => _model; set => SetProperty(ref _model, value); }
    public string VisionModel { get => _visionModel; set => SetProperty(ref _visionModel, value); }
    public double Temperature { get => _temperature; set => SetProperty(ref _temperature, value); }
    public string OcrLanguage { get => _ocrLanguage; set => SetProperty(ref _ocrLanguage, value); }
    public double CaptureIntervalSeconds { get => _captureIntervalSeconds; set => SetProperty(ref _captureIntervalSeconds, value); }
    public bool DryRun { get => _dryRun; set => SetProperty(ref _dryRun, value); }
    public bool RequireConfirmation { get => _requireConfirmation; set => SetProperty(ref _requireConfirmation, value); }
    public int AgentLoopMaxSteps { get => _agentLoopMaxSteps; set => SetProperty(ref _agentLoopMaxSteps, value); }
    public string SttEngine { get => _sttEngine; set => SetProperty(ref _sttEngine, value); }
    public string VoskModelPath { get => _voskModelPath; set => SetProperty(ref _voskModelPath, value); }
    public string TtsVoice { get => _ttsVoice; set => SetProperty(ref _ttsVoice, value); }
    public int TtsRate { get => _ttsRate; set => SetProperty(ref _ttsRate, value); }
    public string VoiceHotkey { get => _voiceHotkey; set => SetProperty(ref _voiceHotkey, value); }
    public string ReadAloudHotkey { get => _readAloudHotkey; set => SetProperty(ref _readAloudHotkey, value); }
    public bool StartCaptureOnLaunch { get => _startCaptureOnLaunch; set => SetProperty(ref _startCaptureOnLaunch, value); }
    public string ApiKeyStatus { get => _apiKeyStatus; set => SetProperty(ref _apiKeyStatus, value); }
    public string TestResult { get => _testResult; set => SetProperty(ref _testResult, value); }
    public string RateLimitsText { get => _rateLimitsText; set => SetProperty(ref _rateLimitsText, value); }
    public bool IsLoading { get => _loading; set => SetProperty(ref _loading, value); }

    public void ApplyFrom(AppSettings s, IReadOnlyList<string> installedVoices, bool hasApiKey)
    {
        IsLoading = true;
        try
        {
            ProviderPreset = ProviderPresets.Contains(s.ProviderPreset) ? s.ProviderPreset : "Custom";
            BaseUrl = s.BaseUrl;
            Model = s.Model;
            VisionModel = s.VisionModel;
            Temperature = s.Temperature;
            OcrLanguage = s.OcrLanguage;
            CaptureIntervalSeconds = s.CaptureIntervalSeconds;
            DryRun = s.DryRun;
            RequireConfirmation = s.RequireConfirmation;
            AgentLoopMaxSteps = s.AgentLoopMaxSteps;
            SttEngine = SttEngines.Contains(s.Voice.SttEngine) ? s.Voice.SttEngine : "none";
            VoskModelPath = s.Voice.VoskModelPath;
            TtsRate = s.Voice.TtsRate;
            VoiceHotkey = s.Hotkeys.VoiceHotkey;
            ReadAloudHotkey = s.Hotkeys.ReadAloudHotkey;
            StartCaptureOnLaunch = s.StartCaptureOnLaunch;

            TtsVoices.Clear();
            TtsVoices.Add(DefaultVoiceLabel);
            foreach (var voice in installedVoices.OrderBy(v => v)) TtsVoices.Add(voice);
            var desired = string.IsNullOrWhiteSpace(s.Voice.TtsVoice) ? DefaultVoiceLabel : s.Voice.TtsVoice;
            if (!TtsVoices.Contains(desired)) TtsVoices.Add(desired);
            TtsVoice = desired;

            ApiKeyStatus = hasApiKey
                ? "API key saved (encrypted with Windows DPAPI). Leave blank to keep it."
                : "No API key saved. Offline rule parser is active.";
            RateLimitsText =
                $"Hard-coded ceilings per 60 seconds (Settings may only lower these): total {SafetyGuardConstants.Total}, clicks {SafetyGuardConstants.Clicks}, likes {SafetyGuardConstants.Likes}, typed characters {SafetyGuardConstants.Typed}, script runs {SafetyGuardConstants.Scripts}.\n" +
                $"Current effective limits: total {Math.Min(s.RateLimits.TotalActionsPerMinute, SafetyGuardConstants.Total)}, clicks {Math.Min(s.RateLimits.ClicksPerMinute, SafetyGuardConstants.Clicks)}, likes {Math.Min(s.RateLimits.LikesPerMinute, SafetyGuardConstants.Likes)}, typed {Math.Min(s.RateLimits.TypedCharactersPerMinute, SafetyGuardConstants.Typed)}, scripts {Math.Min(s.RateLimits.ScriptExecutionsPerMinute, SafetyGuardConstants.Scripts)}.";
        }
        finally
        {
            IsLoading = false;
        }
    }

    public void ApplyTo(AppSettings s)
    {
        s.ProviderPreset = ProviderPreset;
        s.BaseUrl = (BaseUrl ?? string.Empty).Trim();
        s.Model = string.IsNullOrWhiteSpace(Model) ? "gpt-4o-mini" : Model.Trim();
        s.VisionModel = string.IsNullOrWhiteSpace(VisionModel) ? s.Model : VisionModel.Trim();
        s.Temperature = Math.Clamp(double.IsFinite(Temperature) ? Temperature : 0.1, 0, 2);
        s.OcrLanguage = string.IsNullOrWhiteSpace(OcrLanguage) ? "auto" : OcrLanguage.Trim();
        s.CaptureIntervalSeconds = Math.Clamp(CaptureIntervalSeconds > 0 ? CaptureIntervalSeconds : 2.0, 0.5, 60);
        s.DryRun = DryRun;
        s.RequireConfirmation = RequireConfirmation;
        s.AgentLoopMaxSteps = Math.Clamp(AgentLoopMaxSteps <= 0 ? 12 : AgentLoopMaxSteps, 1, 25);
        s.Voice.SttEngine = string.IsNullOrWhiteSpace(SttEngine) ? "none" : SttEngine.Trim().ToLowerInvariant();
        s.Voice.VoskModelPath = (VoskModelPath ?? string.Empty).Trim();
        s.Voice.TtsVoice = string.Equals(TtsVoice, DefaultVoiceLabel, StringComparison.Ordinal) ? string.Empty : (TtsVoice ?? string.Empty);
        s.Voice.TtsRate = Math.Clamp(TtsRate, -10, 10);
        s.Hotkeys.VoiceHotkey = string.IsNullOrWhiteSpace(VoiceHotkey) ? "Ctrl+Alt+Space" : VoiceHotkey.Trim();
        s.Hotkeys.ReadAloudHotkey = string.IsNullOrWhiteSpace(ReadAloudHotkey) ? "Ctrl+Alt+R" : ReadAloudHotkey.Trim();
        s.StartCaptureOnLaunch = StartCaptureOnLaunch;
    }

    /// <summary>Fills provider defaults when the user picks a preset. Returns false for Custom or while loading.</summary>
    public bool ApplyProviderPreset()
    {
        if (IsLoading) return false;
        switch (ProviderPreset)
        {
            case "OpenAI":
                BaseUrl = "https://api.openai.com/v1";
                Model = "gpt-4o-mini";
                VisionModel = "gpt-4o-mini";
                return true;
            case "OpenRouter":
                BaseUrl = "https://openrouter.ai/api/v1";
                Model = "openai/gpt-4o-mini";
                VisionModel = "openai/gpt-4o-mini";
                return true;
            case "Groq":
                BaseUrl = "https://api.groq.com/openai/v1";
                Model = "llama-3.3-70b-versatile";
                VisionModel = "";
                return true;
            case "Ollama (local)":
                BaseUrl = "http://localhost:11434/v1";
                Model = "llama3.2";
                VisionModel = "llava";
                return true;
            case "LM Studio (local)":
                BaseUrl = "http://localhost:1234/v1";
                Model = "local-model";
                VisionModel = "local-model";
                return true;
            default:
                return false;
        }
    }
}

public static class SafetyGuardConstants
{
    public const int Total = Core.Services.SafetyGuard.HardTotalActions;
    public const int Clicks = Core.Services.SafetyGuard.HardClicks;
    public const int Likes = Core.Services.SafetyGuard.HardLikes;
    public const int Typed = Core.Services.SafetyGuard.HardTypedCharacters;
    public const int Scripts = Core.Services.SafetyGuard.HardScriptExecutions;
}
