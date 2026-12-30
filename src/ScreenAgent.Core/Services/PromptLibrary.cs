using System.Reflection;
using System.Text;

namespace ScreenAgent.Core.Services;

public static class PromptLibrary
{
    private const string ResourceName = "ScreenAgent.Core.system_prompt_command_enhancer.txt";
    private static readonly Lazy<string> EnhancerPrompt = new(LoadEnhancerPrompt, LazyThreadSafetyMode.ExecutionAndPublication);

    public static string CommandEnhancerSystemPrompt => EnhancerPrompt.Value;

    public static string AgentLoopSystemPrompt => """
You are ScreenAgent's autonomous desktop loop controller. You see a compact snapshot of the screen and the user's goal.
Return EXACTLY ONE JSON object and nothing else, with this shape:
{
  "thought": "one short sentence about the current screen and what to do next",
  "done": false,
  "action": { "type": "<one primitive from the ScreenAgent schema>", ... }
}
Rules:
- Emit exactly one action per turn, using only ScreenAgent primitives (click_text, click_at, press_key, type_text, open_url, media, wait, scroll, etc.).
- Prefer click_text over click_at. Use click_at with coordinates from the interactiveElements bounds when necessary.
- When the goal has been achieved or is visibly already satisfied, return {"thought":"...","done":true,"action":null}.
- Never emit agent_loop, execute_script or system actions from inside the loop unless the goal explicitly requires them.
- Keep actions small and verifiable. Do not repeat an action that clearly did nothing; try an alternative.
- Output JSON only. No markdown, no prose outside the JSON object.
""";

    private static string LoadEnhancerPrompt()
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(ResourceName);
        if (stream is null)
        {
            throw new InvalidOperationException($"Embedded prompt resource '{ResourceName}' was not found. Rebuild ScreenAgent.Core.");
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
