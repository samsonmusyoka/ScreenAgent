using ScreenAgent.Core.Models;
using ScreenAgent.Core.Services;

namespace ScreenAgent.Tests;

public class OfflineCommandParserTests
{
    private readonly OfflineCommandParser _parser = new();

    [Fact]
    public void OpenYoutubeAndSearch_SplitsIntoOpenThenContextualSearch()
    {
        var plan = _parser.Parse("open youtube and search lofi beats");

        Assert.True(PlanValidator.Validate(plan).IsValid);
        Assert.Contains(plan.Actions, a => a.Type == ActionTypes.OpenUrl && a.Url!.Contains("youtube.com", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.Actions, a => a.Type == ActionTypes.Search && a.Query == "lofi beats" && a.Engine == "youtube");
    }

    [Fact]
    public void UnknownFreeFormCommand_NeverRefuses_EmitsAgentLoop()
    {
        var plan = _parser.Parse("make me a sandwich");

        Assert.True(PlanValidator.Validate(plan).IsValid);
        var action = Assert.Single(plan.Actions);
        Assert.Equal(ActionTypes.AgentLoop, action.Type);
        Assert.Equal("make me a sandwich", action.Goal);
        Assert.True(action.MaxSteps is > 0);
    }

    [Fact]
    public void RelativeSchedule_SetsTopLevelEnvelopeAndKeepsInnerAction()
    {
        var plan = _parser.Parse("in 10 minutes open notepad");

        Assert.True(PlanValidator.Validate(plan).IsValid);
        Assert.NotNull(plan.Schedule);
        Assert.Equal(600, plan.Schedule!.DelaySeconds);
        Assert.Null(plan.Schedule.Repeat);
        var action = Assert.Single(plan.Actions);
        Assert.Equal(ActionTypes.LaunchApp, action.Type);
        Assert.Equal("notepad.exe", action.Path);
    }

    [Fact]
    public void RecurringSchedule_SetsRepeatInterval()
    {
        var plan = _parser.Parse("every 30 seconds mute");

        Assert.NotNull(plan.Schedule);
        Assert.Equal(30, plan.Schedule!.DelaySeconds);
        Assert.NotNull(plan.Schedule.Repeat);
        Assert.Equal(30, plan.Schedule.Repeat!.EverySeconds);
        Assert.Equal(ActionTypes.Volume, Assert.Single(plan.Actions).Type);
    }

    [Fact]
    public void ForcedActions_MarkPlanRequiresConfirmation()
    {
        var plan = _parser.Parse("shut down");

        Assert.True(plan.RequiresConfirmation);
        var action = Assert.Single(plan.Actions);
        Assert.Equal(ActionTypes.System, action.Type);
        Assert.Equal("shutdown", action.Action);
        Assert.True(action.Confirm);
    }

    [Fact]
    public void ScriptCommand_IsExecuteScriptAndAlwaysConfirmed()
    {
        var plan = _parser.Parse("run powershell script: Get-Date");

        Assert.True(plan.RequiresConfirmation);
        var action = Assert.Single(plan.Actions);
        Assert.Equal(ActionTypes.ExecuteScript, action.Type);
        Assert.Equal("powershell", action.Language);
        Assert.Equal("Get-Date", action.Script);
        Assert.True(SafetyGuard.IsHardForcedAction(action));
    }

    [Fact]
    public void LikeBatch_UsesForEachElementWithLikeInnerAction()
    {
        var plan = _parser.Parse("like 5 posts");

        Assert.True(PlanValidator.Validate(plan).IsValid);
        var action = Assert.Single(plan.Actions);
        Assert.Equal(ActionTypes.ForEachElement, action.Type);
        Assert.Equal(5, action.Max);
        Assert.Equal("Like", action.Matching);
        Assert.Contains(action.Actions!, a => a.Type == ActionTypes.Like);
    }

    [Fact]
    public void CompoundCommand_SplitsIntoOrderedActions()
    {
        var plan = _parser.Parse("open notepad and type hello world");

        Assert.True(PlanValidator.Validate(plan).IsValid);
        Assert.Collection(plan.Actions,
            first =>
            {
                Assert.Equal(ActionTypes.LaunchApp, first.Type);
                Assert.Equal("notepad.exe", first.Path);
            },
            second =>
            {
                Assert.Equal(ActionTypes.TypeText, second.Type);
                Assert.Equal("hello world", second.Text);
            });
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyCommand_IsRejected(string command)
    {
        Assert.Throws<ArgumentException>(() => _parser.Parse(command));
    }
}
