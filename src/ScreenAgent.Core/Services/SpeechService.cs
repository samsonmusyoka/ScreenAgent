using System.Speech.Synthesis;
using ScreenAgent.Core.Abstractions;

namespace ScreenAgent.Core.Services;

/// <summary>Text-to-speech via the built-in Windows SAPI stack (System.Speech).</summary>
public sealed class SpeechService : ISpeechService, IDisposable
{
    private readonly SettingsService _settings;
    private readonly SpeechSynthesizer? _synth;
    private readonly SemaphoreSlim _speakGate = new(1, 1);
    private bool _disposed;

    public bool IsAvailable { get; }
    public string LastError { get; private set; } = string.Empty;

    public SpeechService(SettingsService settings)
    {
        _settings = settings;
        try
        {
            _synth = new SpeechSynthesizer();
            _synth.SetOutputToDefaultAudioDevice();
            _synth.Rate = Math.Clamp(settings.Current.Voice.TtsRate, -10, 10);
            IsAvailable = true;
        }
        catch (Exception ex)
        {
            _synth = null;
            IsAvailable = false;
            LastError = "TTS unavailable: " + ex.Message;
        }
    }

    public IReadOnlyList<string> GetVoices()
    {
        if (_synth is null) return Array.Empty<string>();
        try { return _synth.GetInstalledVoices().Where(v => v.Enabled).Select(v => v.VoiceInfo.Name).ToList(); }
        catch { return Array.Empty<string>(); }
    }

    public async Task SpeakAsync(string text, CancellationToken ct = default)
    {
        if (_synth is null || string.IsNullOrWhiteSpace(text)) return;
        text = text.Trim();
        if (text.Length > 4000) text = text[..4000] + "…";
        ct.ThrowIfCancellationRequested();

        await _speakGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ApplyVoiceSettings();
            using var registration = ct.Register(() =>
            {
                try { _synth.SpeakAsyncCancelAll(); } catch { }
            });

            await Task.Run(() =>
            {
                try { _synth.Speak(text); }
                catch (Exception ex) { LastError = "TTS failed: " + ex.Message; }
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        finally
        {
            _speakGate.Release();
        }
    }

    public void StopSpeaking()
    {
        if (_synth is null) return;
        try { _synth.SpeakAsyncCancelAll(); } catch { }
    }

    private void ApplyVoiceSettings()
    {
        if (_synth is null) return;
        try
        {
            _synth.Rate = Math.Clamp(_settings.Current.Voice.TtsRate, -10, 10);
            var desired = _settings.Current.Voice.TtsVoice;
            if (string.IsNullOrWhiteSpace(desired)) return;
            if (_synth.Voice.Name.Equals(desired, StringComparison.OrdinalIgnoreCase)) return;
            if (_synth.GetInstalledVoices().Any(v => v.Enabled && v.VoiceInfo.Name.Equals(desired, StringComparison.OrdinalIgnoreCase)))
                _synth.SelectVoice(desired);
        }
        catch (Exception ex)
        {
            LastError = "TTS voice selection failed: " + ex.Message;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _synth?.SpeakAsyncCancelAll(); } catch { }
        try { _synth?.Dispose(); } catch { }
        _speakGate.Dispose();
    }
}
