using ScreenAgent.Core.Models;
using ScreenAgent.Core.Services;

namespace ScreenAgent.Tests;

public class CommandEnhancerTests
{
    [Fact]
    public async Task ValidLlmJson_FromProseAndCodeFence_IsUsedDirectly()
    {
        using var h = new TestHarness(llm: new FakeLlmClient
        {
            IsConfigured = true,
            Responder = (_, _) => "Sure! Here is the plan:\n```json\n{\"intent\":\"open_example\",\"actions\":[{\"type\":\"open_url\",\"url\":\"https://example.com\"}],\"explanation\":\"Open example.com\"}\n```\nDone."
        });
        var enhancer = new CommandEnhancer(h.Llm, h.Screens, h.Log);

        var plan = await enhancer.EnhanceAsync("go to example");

        Assert.Equal("open_example", plan.Intent);
        Assert.Equal("Open example.com", plan.Explanation);
        var action = Assert.Single(plan.Actions);
        Assert.Equal(ActionTypes.OpenUrl, action.Type);
        Assert.Equal("https://example.com", action.Url);
        Assert.Equal(1, h.Llm.CompleteCalls);
        Assert.True(PlanValidator.Validate(plan).IsValid);
    }

    [Fact]
    public async Task InvalidJson_FallsBackToOfflineParser()
    {
        using var h = new TestHarness(llm: new FakeLlmClient
        {
            IsConfigured = true,
            Responder = (_, _) => "I cannot help with that, sorry."
        });
        var enhancer = new CommandEnhancer(h.Llm, h.Screens, h.Log);

        var plan = await enhancer.EnhanceAsync("open notepad");

        var action = Assert.Single(plan.Actions);
        Assert.Equal(ActionTypes.LaunchApp, action.Type);
        Assert.Equal("notepad.exe", action.Path);
        Assert.Contains("using offline parser", h.LogText);
    }

    [Fact]
    public async Task UnknownPrimitive_FailsValidationAndFallsBackToOfflineParser()
    {
        using var h = new TestHarness(llm: new FakeLlmClient
        {
            IsConfigured = true,
            Responder = (_, _) => "{\"intent\":\"teleport\",\"actions\":[{\"type\":\"teleport_to_moon\"}],\"explanation\":\"Impossible\"}"
        });
        var enhancer = new CommandEnhancer(h.Llm, h.Screens, h.Log);

        var plan = await enhancer.EnhanceAsync("set volume to 25");

        var action = Assert.Single(plan.Actions);
        Assert.Equal(ActionTypes.Volume, action.Type);
        Assert.Equal("set", action.Action);
        Assert.Equal(25, action.Level);
        Assert.Contains("failed validation", h.LogText);
    }

    [Fact]
    public async Task LlmException_FallsBackToOfflineParser()
    {
        using var h = new TestHarness(llm: new FakeLlmClient
        {
            IsConfigured = true,
            Responder = (_, _) => throw new HttpRequestException("network down")
        });
        var enhancer = new CommandEnhancer(h.Llm, h.Screens, h.Log);

        var plan = await enhancer.EnhanceAsync("scroll down");

        var action = Assert.Single(plan.Actions);
        Assert.Equal(ActionTypes.Scroll, action.Type);
        Assert.Equal("down", action.Direction);
        Assert.Contains("network down", h.LogText);
    }

    [Fact]
    public async Task ForcedConfirmationCategory_IsElevatedToPlanLevel()
    {
        using var h = new TestHarness(llm: new FakeLlmClient
        {
            IsConfigured = true,
            Responder = (_, _) =>
                "{\"intent\":\"send_message\",\"requiresConfirmation\":false,\"actions\":[{\"type\":\"send_message\",\"app\":\"whatsapp\",\"to\":\"Mom\",\"text\":\"hello\"}],\"explanation\":\"Send a WhatsApp message\"}"
        });
        var enhancer = new CommandEnhancer(h.Llm, h.Screens, h.Log);

        var plan = await enhancer.EnhanceAsync("message mom on whatsapp saying hello");

        Assert.True(plan.RequiresConfirmation);
        Assert.True(PlanValidator.Validate(plan).IsValid);
        Assert.True(SafetyGuard.PlanRequiresForcedConfirmation(plan));
        Assert.Equal(ActionTypes.SendMessage, Assert.Single(plan.Actions).Type);
    }

    [Fact]
    public async Task EmptyCommand_Throws()
    {
        using var h = new TestHarness();
        var enhancer = new CommandEnhancer(h.Llm, h.Screens, h.Log);

        await Assert.ThrowsAsync<ArgumentException>(() => enhancer.EnhanceAsync("   "));
    }
}
