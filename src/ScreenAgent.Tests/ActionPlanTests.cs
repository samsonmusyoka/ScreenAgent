using System.Text.Json;
using ScreenAgent.Core.Models;

namespace ScreenAgent.Tests;

public class ActionPlanTests
{
    [Fact]
    public void ExtractJsonObject_HandlesProseBracesInsideStringsAndCodeFence()
    {
        var raw = "Prefix text {\"intent\":\"log\",\"actions\":[{\"type\":\"log\",\"text\":\"a } brace and { another\"}],\"explanation\":\"Log it\"} trailing {not json}";
        var json = ActionJson.ExtractJsonObject(raw);

        Assert.NotNull(json);
        using var doc = JsonDocument.Parse(json!);
        Assert.Equal("log", doc.RootElement.GetProperty("intent").GetString());
        Assert.Equal("a } brace and { another", doc.RootElement.GetProperty("actions")[0].GetProperty("text").GetString());

        var fenced = ActionJson.ExtractJsonObject("```json\n{\"intent\":\"x\",\"actions\":[]}\n```");
        Assert.Equal("{\"intent\":\"x\",\"actions\":[]}", fenced);
        Assert.Null(ActionJson.ExtractJsonObject("no json here"));
    }

    [Fact]
    public void RoundTrip_PreservesNestedSchemaAndUnknownFields()
    {
        var plan = new ActionPlan
        {
            Intent = "roundtrip",
            Explanation = "Round trip all fields",
            RequiresConfirmation = true,
            Schedule = new ScheduleSpec { DelaySeconds = 15, Repeat = new RepeatSpec { EverySeconds = 60 } },
            Actions =
            {
                new PlannedAction
                {
                    Type = ActionTypes.If,
                    Condition = new ConditionSpec { TextVisible = "Sign in" },
                    Then = new List<PlannedAction> { new() { Type = ActionTypes.ClickText, Text = "Sign in", Role = "button" } },
                    Else = new List<PlannedAction> { new() { Type = ActionTypes.Wait, Ms = 500 } }
                },
                new PlannedAction
                {
                    Type = ActionTypes.Custom,
                    Name = "vendor_extension",
                    Params = new Dictionary<string, JsonElement> { ["answer"] = JsonSerializer.SerializeToElement(42) },
                    Extra = new Dictionary<string, JsonElement> { ["futureField"] = JsonSerializer.SerializeToElement("kept") }
                }
            }
        };

        var json = ActionJson.Serialize(plan);
        var copy = ActionJson.DeserializePlan(json);

        Assert.NotNull(copy);
        Assert.Equal("roundtrip", copy!.Intent);
        Assert.Equal(15, copy.Schedule!.DelaySeconds);
        Assert.Equal(60, copy.Schedule.Repeat!.EverySeconds);
        Assert.Equal(2, copy.Actions.Count);
        Assert.Equal(ActionTypes.If, copy.Actions[0].Type);
        Assert.Equal("Sign in", copy.Actions[0].Condition!.TextVisible);
        Assert.Equal(ActionTypes.Wait, copy.Actions[0].Else![0].Type);
        Assert.Equal(500, copy.Actions[0].Else![0].Ms);
        Assert.Equal("vendor_extension", copy.Actions[1].Name);
        Assert.Equal(42, copy.Actions[1].Params!["answer"].GetInt32());
        Assert.Equal("kept", copy.Actions[1].Extra!["futureField"].GetString());
        Assert.True(PlanValidator.Validate(copy).IsValid);
    }

    [Fact]
    public void PlanValidator_RejectsEmptyUnknownAndInvalidOnFail()
    {
        Assert.False(PlanValidator.Validate(null).IsValid);
        Assert.False(PlanValidator.Validate(new ActionPlan { Intent = "x" }).IsValid);
        Assert.False(PlanValidator.Validate(new ActionPlan { Intent = "x", Actions = { new PlannedAction { Type = "not_a_primitive" } } }).IsValid);
        Assert.False(PlanValidator.Validate(new ActionPlan { Intent = "x", Actions = { new PlannedAction { Type = ActionTypes.Wait, OnFail = "explode" } } }).IsValid);

        var valid = new ActionPlan { Intent = "x", Actions = { new PlannedAction { Type = ActionTypes.Wait, Ms = 1 } } };
        Assert.True(PlanValidator.Validate(valid).IsValid);
    }

    [Fact]
    public void EverySchemaPrimitive_IsRegistered()
    {
        Assert.Contains(ActionTypes.DescribeScreen, ActionTypes.All);
        Assert.Contains(ActionTypes.ReadScreen, ActionTypes.All);
        Assert.Contains(ActionTypes.AskLlm, ActionTypes.All);
        Assert.Contains(ActionTypes.AgentLoop, ActionTypes.All);
        Assert.Contains(ActionTypes.ExecuteScript, ActionTypes.All);
        Assert.Contains(ActionTypes.ForEachElement, ActionTypes.All);
        Assert.Contains(ActionTypes.Parallel, ActionTypes.All);
        Assert.Contains(ActionTypes.Custom, ActionTypes.All);
        Assert.True(ActionTypes.All.Count >= 55);
    }
}
