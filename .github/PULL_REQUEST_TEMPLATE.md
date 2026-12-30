## Summary

Describe what this pull request changes and why.

## Type of change

- [ ] Bug fix
- [ ] New feature / primitive
- [ ] Parser or enhancer improvement
- [ ] Documentation
- [ ] Tests only
- [ ] Refactor / maintenance

## Safety checklist

- [ ] Forced confirmations and hard rate ceilings are unchanged (or strengthened with tests).
- [ ] Kill switch (`Ctrl+Alt+Q`) still aborts plans, auto-scroll, TTS and pending schedules.
- [ ] Dry-run still never prompts, executes or consumes rate budget.
- [ ] API keys remain DPAPI-encrypted and never logged.
- [ ] Tests have no real desktop side effects (no real clicks, typing, launches, script execution or external network calls).

## Validation

- [ ] `dotnet build ScreenAgent.sln -c Release` succeeds with no new warnings.
- [ ] `dotnet test src/ScreenAgent.Tests/ScreenAgent.Tests.csproj -c Release` passes.
- [ ] UI changes were checked manually (describe below, screenshots welcome).
- [ ] Docs updated (`README.md`, `system_prompt_command_enhancer.txt`, `CONTRIBUTING.md`) when behaviour or schema changed.

Commands and results:

```text

```

## Related issues

Closes #
