using ScreenAgent.Core.Models;
using ScreenAgent.Core.Services;

namespace ScreenAgent.Tests;

public class AgentLoopEngineTests
{
    private const string ClickNextJson = "{\"thought\":\"click next\",\"done\":false,\"action\":{\"type\":\"click_text\",\"text\":\"Next\"}}";
    private const string DoneJson = "{\"thought\":\"finished\",\"done\":true,\"action\":null}";

    private static AgentLoopEngine CreateEngine(TestHarness h, FakeActionRunner runner) =>
        new(runner, h.Llm, h.Screens, h.Safety, h.Settings, h.Log);

    [Fact]
    public async Task Loop_StopsAtConfiguredMaxSteps_WhenLlmNeverFinishes()
    {
        using var h = new TestHarness(s => s.AgentLoopMaxSteps = 4, llm: new FakeLlmClient
        {
            IsConfigured = true,
            Responder = (_, _) => ClickNextJson
        });
        var runner = new FakeActionRunner();
        var engine = CreateEngine(h, runner);

        // Request more steps than allowed: the configured cap must win.
        var result = await engine.RunAsync("click Next forever", maxSteps: 100, stopWhen: null);

        Assert.False(result.Success);
        Assert.False(result.Done);
        Assert.Equal(4, result.Steps);
        Assert.Equal(4, result.Trace.Count);
        Assert.Equal(4, runner.Actions.Count);
        Assert.Equal(4, h.Llm.CompleteCalls);
        Assert.All(runner.Actions, a => Assert.Equal(ActionTypes.ClickText, a.Type));
        Assert.Contains("without finishing", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Loop_IsClampedToHardStepCap25()
    {
        using var h = new TestHarness(s => s.AgentLoopMaxSteps = 999, llm: new FakeLlmClient
        {
            IsConfigured = true,
            Responder = (_, _) => ClickNextJson
        });
        var runner = new FakeActionRunner();
        var engine = CreateEngine(h, runner);

        var result = await engine.RunAsync("endless", maxSteps: 999, stopWhen: null);

        Assert.False(result.Success);
        Assert.Equal(AgentLoopEngine.HardStepCap, result.Steps);
        Assert.Equal(AgentLoopEngine.HardStepCap, runner.Actions.Count);
        Assert.Equal(AgentLoopEngine.HardStepCap, h.Llm.CompleteCalls);
    }

    [Fact]
    public async Task Loop_StopsPromptlyWhenLlmReportsDone()
    {
        var calls = 0;
        using var h = new TestHarness(llm: new FakeLlmClient
        {
            IsConfigured = true,
            Responder = (_, _) => ++calls == 1 ? ClickNextJson : DoneJson
        });
        var runner = new FakeActionRunner();
        var engine = CreateEngine(h, runner);

        var result = await engine.RunAsync("click Next once", maxSteps: 5, stopWhen: null);

        Assert.True(result.Success);
        Assert.True(result.Done);
        Assert.Equal(1, result.Steps);
        Assert.Single(runner.Actions);
        Assert.Equal(2, h.Llm.CompleteCalls);
        Assert.Equal("finished", result.Message);
    }

    [Fact]
    public async Task Loop_RejectsNestedAgentLoop_WithoutExecutingIt()
    {
        using var h = new TestHarness(s => s.AgentLoopMaxSteps = 3, llm: new FakeLlmClient
        {
            IsConfigured = true,
            Responder = (_, _) => "{\"thought\":\"recurse\",\"done\":false,\"action\":{\"type\":\"agent_loop\",\"goal\":\"do it all again\"}}"
        });
        var runner = new FakeActionRunner();
        var engine = CreateEngine(h, runner);

        var result = await engine.RunAsync("nested loop", maxSteps: 3, stopWhen: null);

        Assert.False(result.Success);
        Assert.Equal(3, result.Steps);
        Assert.Empty(runner.Actions);
        Assert.All(result.Trace, step => Assert.Contains("Nested agent_loop", step.Result, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Loop_StopCondition_EndsBeforeCallingLlm()
    {
        using var h = new TestHarness(llm: new FakeLlmClient
        {
            IsConfigured = true,
            Responder = (_, _) => ClickNextJson
        });
        h.Screens.State.Url = "https://example.test/checkout/success";
        var runner = new FakeActionRunner();
        var engine = CreateEngine(h, runner);

        var result = await engine.RunAsync("reach checkout", maxSteps: 6, stopWhen: "url_contains: /checkout/success");

        Assert.True(result.Success);
        Assert.True(result.Done);
        Assert.Equal(0, result.Steps);
        Assert.Equal(0, h.Llm.CompleteCalls);
        Assert.Empty(runner.Actions);
        Assert.Contains("Stop condition", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Loop_InvalidJsonTwice_StopsEarly()
    {
        using var h = new TestHarness(llm: new FakeLlmClient
        {
            IsConfigured = true,
            Responder = (_, _) => "this is not json"
        });
        var runner = new FakeActionRunner();
        var engine = CreateEngine(h, runner);

        var result = await engine.RunAsync("bad llm", maxSteps: 10, stopWhen: null);

        Assert.False(result.Success);
        Assert.Equal(2, result.Steps);
        Assert.Equal(2, h.Llm.CompleteCalls);
        Assert.Empty(runner.Actions);
        Assert.Contains("invalid agent-loop JSON", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Loop_FailedActionDoesNotEndLoop_ContinuesUntilCap()
    {
        using var h = new TestHarness(s => s.AgentLoopMaxSteps = 3, llm: new FakeLlmClient
        {
            IsConfigured = true,
            Responder = (_, _) => ClickNextJson
        });
        var runner = new FakeActionRunner { Behavior = _ => ActionOutcome.Fail("element missing") };
        var engine = CreateEngine(h, runner);

        var result = await engine.RunAsync("click missing", maxSteps: 3, stopWhen: null);

        Assert.False(result.Success);
        Assert.Equal(3, runner.Actions.Count);
        Assert.Equal(3, result.Steps);
        Assert.Contains("element missing", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.All(result.Trace, step => Assert.Contains("failed", step.Result, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task OfflineMode_UsesSingleHeuristicAction()
    {
        using var h = new TestHarness(); // FakeLlmClient defaults to not configured
        h.Screens.State.InteractiveElements.Add(new InteractiveElement
        {
            Name = "Submit order",
            Type = "Button",
            Bounds = new RectD(100, 200, 80, 30),
            IsEnabled = true
        });
        var runner = new FakeActionRunner();
        var engine = CreateEngine(h, runner);

        var result = await engine.RunAsync("click Submit order", maxSteps: 5, stopWhen: null);

        Assert.True(result.Success);
        Assert.True(result.Done);
        Assert.Equal(1, result.Steps);
        Assert.Equal(0, h.Llm.CompleteCalls);
        var action = Assert.Single(runner.Actions);
        Assert.Equal(ActionTypes.ClickText, action.Type);
        Assert.Equal("Submit order", action.Text);
        Assert.Contains("offline heuristic", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task KillSwitch_AbortsLoop()
    {
        var runner = new FakeActionRunner();
        using var h = new TestHarness(s => s.AgentLoopMaxSteps = 5, llm: new FakeLlmClient
        {
            IsConfigured = true,
            Responder = (_, _) => ClickNextJson
        });
        runner.Behavior = _ =>
        {
            h.Safety.Kill();
            return ActionOutcome.Ok();
        };
        var engine = CreateEngine(h, runner);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.RunAsync("loop until killed", maxSteps: 5, stopWhen: null));
        Assert.Single(runner.Actions);
    }
}
