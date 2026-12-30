using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ScreenAgent.Core.Models;

namespace ScreenAgent.Core.Services;

/// <summary>Loads/saves settings as JSON. The API key is protected with Windows DPAPI (CurrentUser scope) and never written in plaintext.</summary>
public sealed class SettingsService
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ScreenAgent.ApiKey.v1");
    private readonly string _settingsFile;
    private readonly object _gate = new();

    public AppSettings Current { get; private set; } = new();
    public string SettingsFile => _settingsFile;
    public event Action<AppSettings>? SettingsChanged;

    public SettingsService(string rootDirectory)
    {
        Directory.CreateDirectory(rootDirectory);
        _settingsFile = Path.Combine(rootDirectory, "settings.json");
        Load();
    }

    public void Load()
    {
        lock (_gate)
        {
            AppSettings loaded;
            if (File.Exists(_settingsFile))
            {
                try
                {
                    var json = File.ReadAllText(_settingsFile, Encoding.UTF8);
                    loaded = JsonSerializer.Deserialize<AppSettings>(json, ActionJson.Options) ?? new AppSettings();
                }
                catch
                {
                    loaded = new AppSettings();
                }
            }
            else
            {
                loaded = new AppSettings();
            }

            Normalize(loaded);
            loaded.ApiKey = Unprotect(loaded.EncryptedApiKey);
            Current = loaded;
        }
    }

    public void Save(AppSettings updated, bool clearApiKey = false)
    {
        AppSettings snapshot;
        lock (_gate)
        {
            snapshot = updated.Clone();
            if (clearApiKey)
            {
                snapshot.EncryptedApiKey = string.Empty;
            }
            else if (!string.IsNullOrWhiteSpace(updated.ApiKey))
            {
                snapshot.EncryptedApiKey = Protect(updated.ApiKey.Trim());
            }
            else
            {
                // Blank API key in the form means "keep the existing key".
                snapshot.EncryptedApiKey = Current.EncryptedApiKey;
            }

            Normalize(snapshot);
            var key = string.IsNullOrWhiteSpace(updated.ApiKey) && !clearApiKey ? Unprotect(snapshot.EncryptedApiKey) : updated.ApiKey.Trim();
            var onDisk = snapshot.Clone();
            onDisk.ApiKey = string.Empty;
            var json = JsonSerializer.Serialize(onDisk, ActionJson.PrettyOptions);
            var temp = _settingsFile + ".tmp";
            File.WriteAllText(temp, json, Encoding.UTF8);
            File.Move(temp, _settingsFile, overwrite: true);

            snapshot.ApiKey = clearApiKey ? string.Empty : key;
            Current = snapshot;
        }

        SettingsChanged?.Invoke(Current);
    }

    public void SetApiKey(string? apiKey)
    {
        var copy = Current.Clone();
        copy.ApiKey = apiKey ?? string.Empty;
        Save(copy, clearApiKey: string.IsNullOrWhiteSpace(apiKey));
    }

    public string GetApiKey()
    {
        lock (_gate) return Current.ApiKey ?? string.Empty;
    }

    public bool HasApiKey => !string.IsNullOrWhiteSpace(GetApiKey());

    private static void Normalize(AppSettings s)
    {
        s.BaseUrl = (s.BaseUrl ?? string.Empty).Trim();
        s.Model = string.IsNullOrWhiteSpace(s.Model) ? "gpt-4o-mini" : s.Model.Trim();
        s.VisionModel = string.IsNullOrWhiteSpace(s.VisionModel) ? s.Model : s.VisionModel.Trim();
        s.Temperature = Math.Clamp(s.Temperature, 0.0, 2.0);
        s.CaptureIntervalSeconds = Math.Clamp(s.CaptureIntervalSeconds <= 0 ? 2.0 : s.CaptureIntervalSeconds, 0.5, 60.0);
        s.AgentLoopMaxSteps = Math.Clamp(s.AgentLoopMaxSteps <= 0 ? 12 : s.AgentLoopMaxSteps, 1, 25);
        s.AutoScrollIntervalMs = Math.Clamp(s.AutoScrollIntervalMs <= 0 ? 3000 : s.AutoScrollIntervalMs, 500, 60000);
        s.OcrLanguage = string.IsNullOrWhiteSpace(s.OcrLanguage) ? "auto" : s.OcrLanguage.Trim();
        s.Voice ??= new VoiceSettings();
        s.Hotkeys ??= new HotkeySettings();
        s.RateLimits ??= new RateLimitSettings();
        if (string.IsNullOrWhiteSpace(s.Hotkeys.VoiceHotkey)) s.Hotkeys.VoiceHotkey = "Ctrl+Alt+Space";
        if (string.IsNullOrWhiteSpace(s.Hotkeys.ReadAloudHotkey)) s.Hotkeys.ReadAloudHotkey = "Ctrl+Alt+R";
        // Defense in depth: configuration may only tighten the hard-coded rate caps.
        s.RateLimits.TotalActionsPerMinute = ClampLimit(s.RateLimits.TotalActionsPerMinute, SafetyGuard.HardTotalActions);
        s.RateLimits.ClicksPerMinute = ClampLimit(s.RateLimits.ClicksPerMinute, SafetyGuard.HardClicks);
        s.RateLimits.LikesPerMinute = ClampLimit(s.RateLimits.LikesPerMinute, SafetyGuard.HardLikes);
        s.RateLimits.TypedCharactersPerMinute = ClampLimit(s.RateLimits.TypedCharactersPerMinute, SafetyGuard.HardTypedCharacters);
        s.RateLimits.ScriptExecutionsPerMinute = ClampLimit(s.RateLimits.ScriptExecutionsPerMinute, SafetyGuard.HardScriptExecutions);
    }

    private static int ClampLimit(int configured, int hardCap) => configured <= 0 ? hardCap : Math.Min(configured, hardCap);

    private static string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext)) return string.Empty;
        try
        {
            var bytes = Encoding.UTF8.GetBytes(plaintext);
            var protectedBytes = ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(protectedBytes);
        }
        catch (CryptographicException)
        {
            return string.Empty;
        }
    }

    private static string Unprotect(string? protectedBase64)
    {
        if (string.IsNullOrWhiteSpace(protectedBase64)) return string.Empty;
        try
        {
            var protectedBytes = Convert.FromBase64String(protectedBase64);
            var bytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return string.Empty;
        }
    }
}
