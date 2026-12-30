using System.Text.Json;
using ScreenAgent.Core.Models;
using ScreenAgent.Core.Services;

namespace ScreenAgent.Tests;

public class SettingsServiceTests
{
    private static string NewTempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "ScreenAgent.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    [Fact]
    public void ApiKey_IsEncryptedAtRest_RoundTrips_AndSurvivesBlankSaves()
    {
        var root = NewTempRoot();
        try
        {
            const string secret = "sk-test-secret-0123456789-abcdef";
            var service = new SettingsService(root);
            var updated = service.Current.Clone();
            updated.ApiKey = secret;
            updated.BaseUrl = "https://api.openai.com/v1";
            updated.Model = "gpt-4o-mini";
            service.Save(updated);

            var disk = File.ReadAllText(service.SettingsFile);
            Assert.DoesNotContain(secret, disk);
            using (var doc = JsonDocument.Parse(disk))
            {
                Assert.False(doc.RootElement.TryGetProperty("ApiKey", out _));
                var stored = doc.RootElement.GetProperty("EncryptedApiKey").GetString();
                Assert.False(string.IsNullOrWhiteSpace(stored));
                Assert.NotEqual(secret, stored);
            }

            // A fresh service instance decrypts the key with DPAPI (CurrentUser).
            var reloaded = new SettingsService(root);
            Assert.Equal(secret, reloaded.GetApiKey());
            Assert.True(reloaded.HasApiKey);

            // Saving with a blank key keeps the existing encryption.
            var blank = reloaded.Current.Clone();
            blank.ApiKey = string.Empty;
            blank.Model = "gpt-4o";
            reloaded.Save(blank);
            Assert.Equal(secret, reloaded.GetApiKey());
            Assert.Equal("gpt-4o", new SettingsService(root).Current.Model);

            // Explicit clear removes it.
            reloaded.Save(reloaded.Current.Clone(), clearApiKey: true);
            Assert.False(reloaded.HasApiKey);
            Assert.Equal(string.Empty, new SettingsService(root).GetApiKey());
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void RateLimits_AboveHardCaps_AreClampedOnLoadAndSave()
    {
        using var h = new TestHarness(s =>
        {
            s.RateLimits.TotalActionsPerMinute = 1000;
            s.RateLimits.ClicksPerMinute = 1000;
            s.RateLimits.LikesPerMinute = 1000;
            s.RateLimits.TypedCharactersPerMinute = 100000;
            s.RateLimits.ScriptExecutionsPerMinute = 1000;
        });

        var limits = new SettingsService(h.Root).Current.RateLimits;
        Assert.Equal(SafetyGuard.HardTotalActions, limits.TotalActionsPerMinute);
        Assert.Equal(SafetyGuard.HardClicks, limits.ClicksPerMinute);
        Assert.Equal(SafetyGuard.HardLikes, limits.LikesPerMinute);
        Assert.Equal(SafetyGuard.HardTypedCharacters, limits.TypedCharactersPerMinute);
        Assert.Equal(SafetyGuard.HardScriptExecutions, limits.ScriptExecutionsPerMinute);
    }

    [Fact]
    public void DefaultsAndNormalization_AreSane()
    {
        using var h = new TestHarness(s =>
        {
            s.BaseUrl = "   ";
            s.Model = "  ";
            s.Temperature = 99;
            s.CaptureIntervalSeconds = -5;
            s.AgentLoopMaxSteps = 999;
            s.RateLimits.LikesPerMinute = 0;
        });
        var s = h.Settings.Current;

        Assert.Equal(string.Empty, s.BaseUrl);
        Assert.Equal("gpt-4o-mini", s.Model);
        Assert.Equal(2.0, s.Temperature);
        Assert.Equal(2.0, s.CaptureIntervalSeconds);
        Assert.Equal(AgentLoopEngine.HardStepCap, s.AgentLoopMaxSteps);
        Assert.Equal(SafetyGuard.HardLikes, s.RateLimits.LikesPerMinute);
        Assert.Equal("Ctrl+Alt+Space", s.Hotkeys.VoiceHotkey);
        Assert.Equal("Ctrl+Alt+R", s.Hotkeys.ReadAloudHotkey);
        Assert.Equal("auto", s.OcrLanguage);
    }
}
