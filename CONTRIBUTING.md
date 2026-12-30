# Contributing to ScreenAgent

Thanks for helping make ScreenAgent better. Bug reports, documentation fixes, parser patterns, tests, accessibility improvements and provider compatibility changes are all welcome.

## Before you start

- Read [README.md](README.md), especially **Safety and guardrails** and **Limitations**.
- Search existing issues and pull requests first.
- For security issues, do **not** open a public issue. Follow [SECURITY.md](SECURITY.md).
- For larger features, open an issue describing the use case and proposed design before investing in a large pull request.

## Development setup

Requirements: Windows 10 version 2004+ or Windows 11, and the .NET 8 SDK.

```bash
git clone https://github.com/samsonmusyoka/ScreenAgent.git
cd ScreenAgent
dotnet restore
dotnet build -c Release
dotnet test
dotnet run --project src/ScreenAgent.App -c Release
```

If you install the .NET SDK in a non-default location, make sure `dotnet` is on `PATH` and `DOTNET_ROOT` points at that folder before launching the built `.exe` directly.

## Project conventions

- **Target framework:** `net8.0-windows10.0.19041.0`. Do not lower the Windows version or move the app off .NET 8 without discussion.
- **Language and style:** modern C#, nullable reference types enabled, file-scoped namespaces, four-space indentation, private fields prefixed with `_`, async methods suffixed with `Async`. Match the surrounding file style rather than reformatting unrelated code.
- **MVVM in the app:** view models live in `src/ScreenAgent.App/ViewModels`; keep UI logic out of `ScreenAgent.Core`. `AgentRuntime` is the composition root shared by the app and tests.
- **No new secrets in code.** API keys belong in Settings and are protected with DPAPI. Never log keys, tokens, passwords or full user command payloads that might contain secrets.
- **Dependencies:** avoid adding a package when the .NET 8 BCL or an existing dependency is sufficient. Call out any new dependency and its license in the pull request.

## Safety invariants (do not weaken)

Pull requests that weaken any of these will not be merged:

1. Forced-confirmation categories stay hard-coded in `SafetyGuard` (`execute_script`, scripted `custom`, system lock/sleep/shutdown/restart/logoff, file delete, send_message, comment, share, follow, unfollow, anything with `confirm: true`).
2. Rate-limit hard ceilings stay at **30 total actions, 20 clicks, 3 likes, 400 typed characters, 2 script executions per rolling 60 seconds**. Settings may only lower them.
3. The kill switch stays fixed to `Ctrl+Alt+Q`, cancels plans promptly through linked cancellation tokens, and clears pending scheduled jobs.
4. Dry-run never shows confirmations, executes primitives, touches input/files or consumes rate budget.
5. The API key is never written in plaintext and never logged.
6. Denying a confirmation aborts the action/plan and never gets retried automatically.
7. `agent_loop` stays capped (12 by default, hard cap 25) and cannot nest another `agent_loop`.

When changing executor policy, add or update tests in `src/ScreenAgent.Tests` that prove the invariant still holds.

## Pull request checklist

- [ ] `dotnet build ScreenAgent.sln -c Release` succeeds with no new warnings.
- [ ] `dotnet test src/ScreenAgent.Tests/ScreenAgent.Tests.csproj -c Release` passes.
- [ ] New behaviour has focused tests (parser patterns, enhancer validation, executor dry-run/confirmation paths, scheduler timing, safety gates, etc.).
- [ ] No real desktop side effects in tests: never open URLs, launch apps, send input, write outside temp directories or execute scripts. Use `TestHarness`, fakes and dry-run.
- [ ] README or the prompt file (`system_prompt_command_enhancer.txt`) is updated when the action schema, settings or user-visible behaviour changes.
- [ ] The pull request explains what changed, why, and how it was validated. Include screenshots for UI changes when possible.
- [ ] Unrelated changes are kept out of the diff.

## Adding an action primitive

1. Add typed fields to `PlannedAction` (or use `Extra` only for genuinely custom payloads) and register the type in `ActionTypes.All`.
2. Document it in `system_prompt_command_enhancer.txt` with a JSON example and safety notes.
3. Implement the executor branch in `ActionExecutor.Primitives*.cs`; return `ActionOutcome.Fail` with a clear message for invalid input.
4. Decide whether it belongs in `SafetyGuard.IsHardForcedAction`, `ActionExecutor.IsFlowContainer`, `HasSideEffect` and `SafetyGuard.ComputeCost`.
5. Add parser support when a natural phrase should map to it. Keep the offline parser's never-refuse behaviour: unknown commands become `agent_loop`.
6. Add tests covering success, failure, dry-run and confirmation/rate-limit interactions.

## Reporting bugs

Include:

- Windows version, ScreenAgent version/commit, and how you ran it (`dotnet run` or the built `.exe`).
- Provider preset and whether an LLM was configured (never include the API key).
- The raw command, the enhanced plan JSON and the relevant log lines from `%APPDATA%\ScreenAgent\logs\`.
- What you expected and what happened. Remove personal text, URLs and screenshots before posting logs publicly.

## Community

Be respectful, assume good intent and keep discussions focused on the project. By contributing, you agree that your contributions are licensed under the MIT License.
