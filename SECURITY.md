# Security Policy

ScreenAgent is a full-access desktop automation agent. It can control the mouse and keyboard, launch and close applications, read the screen, access the clipboard and files, and run scripts when explicitly approved. We take security reports seriously.

## Supported versions

| Version | Supported |
|---------|-----------|
| 1.0.x (latest `main`) | Yes |

Please test against the latest `main` branch before reporting.

## Reporting a vulnerability

**Do not open a public issue for a security vulnerability.**

Use GitHub's private vulnerability reporting for this repository:

1. Go to the repository's **Security** tab.
2. Click **Report a vulnerability**.
3. Describe the issue, affected version/commit, reproduction steps and impact.

If private reporting is unavailable, open a minimal public issue asking the maintainers for a private contact channel without disclosing exploit details.

Please include, where applicable:

- the attack scenario and who can trigger it (a crafted LLM response, a malicious plan JSON, a scheduled command, a local file, etc.);
- whether safety guardrails (forced confirmations, rate limits, kill switch, dry-run) can be bypassed or evaded;
- whether API keys or other secrets can be exposed, or whether plaintext leaves the machine;
- a minimal proof of concept that does not harm third parties or run destructive actions.

We will acknowledge receipt, investigate, and coordinate a fix and disclosure timeline with you. Please give us reasonable time to release a fix before public disclosure.

## Security model and known boundaries

- **LLM output is untrusted.** Plans from an LLM are parsed, validated against the schema, and executed through `SafetyGuard` and `ActionExecutor`. Forced confirmations and rate ceilings are enforced in code and cannot be disabled by the model, a plan or `settings.json`.
- **User confirmation is required for sensitive categories.** Scripts, scripted `custom` actions, lock/sleep/shutdown/restart/logoff, file deletion, messages, comments, shares, follows/unfollows and `confirm: true` actions always prompt. A denied or dismissed prompt aborts the action or plan.
- **API key at rest.** Keys are protected with Windows DPAPI (`CurrentUser`) and stored only as an encrypted blob. They are not written to logs or shown again in the UI.
- **Local data is not encrypted beyond the API key.** Screen states, logs, plans and scheduled jobs may contain text read from your screen or commands you typed. The data directory `%APPDATA%\ScreenAgent` relies on your Windows account permissions. Review logs and `jobs.json` before sharing them.
- **Network scope.** ScreenAgent sends data only to the OpenAI-compatible Base URL you configure (plus the Vosk model download if you run the optional script yourself). There is no telemetry and no ScreenAgent-operated server.
- **UAC boundary.** The app does not attempt to bypass User Account Control. It can only automate windows at its own or lower integrity level.
- **Script execution is powerful.** `execute_script` and scripted `custom` actions run PowerShell, cmd or Python with your user privileges after confirmation. Only approve scripts you understand.
- **In-process scheduler.** Scheduled jobs fire only while ScreenAgent is running and are cleared by the kill switch.

## Hardening tips

- Keep **Ask before running plans with side effects** enabled and use **Dry-run mode** while testing new commands or prompts.
- Prefer a local LLM (Ollama/LM Studio) if you do not want screen summaries sent to a cloud provider.
- Use a restricted/low-privilege API key with spending limits for your LLM provider.
- Do not run ScreenAgent elevated unless you need to automate elevated applications.
- Review `%APPDATA%\ScreenAgent\jobs.json` if you share your Windows profile or restore from backups.
- Keep dependencies updated; CI builds and tests on every push and pull request.
