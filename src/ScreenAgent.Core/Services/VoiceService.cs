using System.Text.Json;
using NAudio.Wave;
using ScreenAgent.Core.Models;
using Vosk;

namespace ScreenAgent.Core.Services;

/// <summary>Offline microphone speech-to-text using Vosk. Press the voice hotkey to start, press again to finalize.</summary>
public sealed class VoiceService : IDisposable
{
    private const int SampleRate = 16000;
    private readonly SettingsService _settings;
    private readonly LogService _log;
    private readonly AppPaths _paths;
    private readonly object _gate = new();

    private Model? _model;
    private VoskRecognizer? _recognizer;
    private WaveInEvent? _waveIn;
    private string _committedText = string.Empty;

    public bool IsAvailable { get; private set; }
    public bool IsListening { get; private set; }
    public string AvailabilityMessage { get; private set; } = "Voice model not loaded yet.";
    public string ModelPath { get; private set; } = string.Empty;

    public event Action<string>? PartialResult;
    public event Action<string>? FinalResult;
    public event Action<bool>? ListeningChanged;
    public event Action<string>? Error;

    public VoiceService(SettingsService settings, LogService log, AppPaths paths)
    {
        _settings = settings;
        _log = log;
        _paths = paths;
    }

    public Task<bool> InitializeAsync()
    {
        return Task.Run(() =>
        {
            lock (_gate)
            {
                if (IsAvailable) return true;
                if (!string.Equals(_settings.Current.Voice.SttEngine, "vosk", StringComparison.OrdinalIgnoreCase))
                {
                    AvailabilityMessage = "Speech-to-text is disabled in Settings (STT engine: " + _settings.Current.Voice.SttEngine + "). Text commands still work.";
                    return false;
                }

                var candidates = ResolveModelCandidates();
                var modelDir = candidates.FirstOrDefault(Directory.Exists);
                if (modelDir is null)
                {
                    AvailabilityMessage = "Vosk model not found. Download vosk-model-small-en-us-0.15 and extract it to: " + candidates[0];
                    return false;
                }

                try
                {
                    Vosk.Vosk.SetLogLevel(-1);
                    _model = new Model(modelDir);
                    ModelPath = modelDir;
                    IsAvailable = true;
                    AvailabilityMessage = "Vosk ready: " + Path.GetFileName(modelDir);
                    _log.Info("Vosk model loaded from " + modelDir, "voice");
                    return true;
                }
                catch (Exception ex)
                {
                    _model = null;
                    AvailabilityMessage = "Failed to load Vosk model: " + ex.Message;
                    _log.Warn(AvailabilityMessage, "voice");
                    return false;
                }
            }
        });
    }

    private List<string> ResolveModelCandidates()
    {
        var configured = _settings.Current.Voice.VoskModelPath;
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(configured)) list.Add(configured.Trim());
        const string defaultName = "vosk-model-small-en-us-0.15";
        list.Add(Path.Combine(_paths.ModelsDirectory, defaultName));
        list.Add(Path.Combine(AppContext.BaseDirectory, "models", defaultName));
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public void StartListening()
    {
        lock (_gate)
        {
            if (!IsAvailable || _model is null)
            {
                Error?.Invoke(AvailabilityMessage);
                return;
            }

            if (IsListening) return;
            try
            {
                _committedText = string.Empty;
                _recognizer = new VoskRecognizer(_model, SampleRate);
                _waveIn = new WaveInEvent
                {
                    WaveFormat = new WaveFormat(SampleRate, 16, 1),
                    BufferMilliseconds = 100,
                    NumberOfBuffers = 4,
                    DeviceNumber = -1
                };
                _waveIn.DataAvailable += OnDataAvailable;
                _waveIn.RecordingStopped += OnRecordingStopped;
                _waveIn.StartRecording();
                IsListening = true;
                ListeningChanged?.Invoke(true);
            }
            catch (Exception ex)
            {
                AvailabilityMessage = "Microphone unavailable: " + ex.Message;
                CleanupAudio();
                IsListening = false;
                ListeningChanged?.Invoke(false);
                Error?.Invoke(AvailabilityMessage);
            }
        }
    }

    public Task<string> StopListeningAsync()
    {
        string final;
        lock (_gate)
        {
            if (!IsListening) return Task.FromResult(string.Empty);
            final = FinishLocked();
        }
        return Task.FromResult(final);
    }

    private string FinishLocked()
    {
        try { _waveIn?.StopRecording(); } catch { }
        string tail = string.Empty;
        try
        {
            if (_recognizer is not null)
            {
                var json = _recognizer.FinalResult();
                tail = ExtractTextField(json, "text");
            }
        }
        catch { }

        var final = Join(_committedText, tail);
        _committedText = string.Empty;
        CleanupAudio();
        IsListening = false;
        ListeningChanged?.Invoke(false);
        FinalResult?.Invoke(final);
        return final;
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        lock (_gate)
        {
            if (!IsListening || _recognizer is null) return;
            try
            {
                var accepted = _recognizer.AcceptWaveform(e.Buffer, e.BytesRecorded);
                if (accepted)
                {
                    var text = ExtractTextField(_recognizer.Result(), "text");
                    _committedText = Join(_committedText, text);
                    var combined = _committedText;
                    if (!string.IsNullOrWhiteSpace(combined)) PartialResult?.Invoke(combined);
                }
                else
                {
                    var partial = ExtractTextField(_recognizer.PartialResult(), "partial");
                    var combined = Join(_committedText, partial);
                    if (!string.IsNullOrWhiteSpace(combined)) PartialResult?.Invoke(combined);
                }
            }
            catch (Exception ex)
            {
                _log.Warn("Vosk recognizer error: " + ex.Message, "voice");
            }
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null) _log.Warn("Microphone recording stopped: " + e.Exception.Message, "voice");
    }

    private void CleanupAudio()
    {
        if (_waveIn is not null)
        {
            _waveIn.DataAvailable -= OnDataAvailable;
            _waveIn.RecordingStopped -= OnRecordingStopped;
            try { _waveIn.Dispose(); } catch { }
            _waveIn = null;
        }
        try { _recognizer?.Dispose(); } catch { }
        _recognizer = null;
    }

    private static string Join(string a, string b)
    {
        if (string.IsNullOrWhiteSpace(a)) return (b ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(b)) return a.Trim();
        return a.Trim() + " " + b.Trim();
    }

    private static string ExtractTextField(string json, string field)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty(field, out var value) ? value.GetString() ?? string.Empty : string.Empty;
        }
        catch { return string.Empty; }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (IsListening) FinishLocked();
            try { _model?.Dispose(); } catch { }
            _model = null;
            IsAvailable = false;
        }
    }
}
