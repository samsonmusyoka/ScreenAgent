<div align="center">

# ScreenAgent

### Open-source Windows desktop AI agent, screen reader & desktop automation copilot

**See what is on your screen. Understand plain English or voice. Operate your PC safely.**

[![CI](https://github.com/samsonmusyoka/ScreenAgent/actions/workflows/ci.yml/badge.svg)](https://github.com/samsonmusyoka/ScreenAgent/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)
[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4.svg)](https://dotnet.microsoft.com/download/dotnet/8.0)
[![Platform: Windows 10/11](https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011-0078D6.svg)](#requirements)
[![PRs welcome](https://img.shields.io/badge/PRs-welcome-brightgreen.svg)](CONTRIBUTING.md)

</div>

---

**ScreenAgent** is a free, open-source **computer-use AI agent for Windows** built with **.NET 8, WPF and C#**. It reads your screen using on-device **Windows OCR and UI Automation**, turns a natural-language or voice command into a validated JSON action plan, and executes it with a full-access desktop automation engine.

Use it as a **voice assistant**, an **AI screen reader for accessibility**, a **scheduled task automator**, or a **desktop copilot** that can open apps, browse, click, type, play media, run scripts and drive multi-step workflows. It works with any OpenAI-compatible LLM (OpenAI, OpenRouter, Groq, Ollama, LM Studio or a custom endpoint) and still works offline with a deterministic built-in command parser when no API key is configured.

> **Full-access automation with hard-coded safety rails.** ScreenAgent can control your mouse, keyboard, windows, clipboard, files and power state. Confirmations for sensitive categories, rate limits and the kill switch are enforced by the executor and cannot be bypassed by the LLM, the plan or the settings file. Read [Safety and guardrails](#safety-and-guardrails) before running it unattended.

## Table of contents

- [Why ScreenAgent?](#why-screenagent)
- [Features](#features)
- [Requirements](#requirements)
- [Quick start](#quick-start)
- [First run](#first-run)
- [Connect an LLM](#connect-an-llm)
- [Local AI with Ollama or LM Studio](#local-ai-with-ollama-or-lm-studio)
- [Vision model](#vision-model)
- [Voice input and screen-reader speech](#voice-input-and-screen-reader-speech)
- [Keyboard shortcuts](#keyboard-shortcuts)
- [How commands are executed](#how-commands-are-executed)
- [Action schema](#action-schema)
- [Scheduling and auto-scroll](#scheduling-and-auto-scroll)
- [Safety and guardrails](#safety-and-guardrails)
- [Data, configuration and logs](#data-configuration-and-logs)
- [Architecture and project layout](#architecture-and-project-layout)
- [Troubleshooting](#troubleshooting)
- [Limitations](#limitations)
- [Contributing](#contributing)
- [Security](#security)
- [License](#license)

## Why ScreenAgent?

- **Screen-aware, not blind.** Every command is enhanced with the active window, URL, visible text, an OCR dump and a ranked list of interactive UI Automation controls.
- **Truly open source.** MIT licensed, readable C#, no telemetry, no account, no cloud lock-in. Bring your own API key or run a local model.
- **Works without an LLM.** The deterministic offline parser still maps many commands to actions, and anything it cannot map becomes an `agent_loop` goal instead of a refusal.
- **Broad desktop control.** More than 60 typed primitives cover navigation, windows, pointer, keyboard, media, clipboard, files, social actions, flow control, scripts, scheduling and an escape hatch.
- **Built for safety.** Forced confirmations, hard rate ceilings, dry-run mode, structured per-action logs and a global kill switch that cancels plans and pending schedules in milliseconds.
- **Accessible by design.** Text-to-speech screen reading, push-to-talk voice commands and a keyboard-first workflow sit alongside the four-tab GUI and system tray icon.

## Features

| Area | What you get |
|------|--------------|
| **Live Screen** | GDI multi-monitor capture, Windows.Media.Ocr text recognition, UI Automation tree walking, active window and URL detection, thumbnail preview, OCR text and interactive element list. |
| **Command** | Natural-language input or push-to-talk voice, LLM command enhancer with strict JSON validation, offline parser fallback, enhanced plan JSON, execution summary and live log stream. |
| **Scheduler** | Persistent one-shot and recurring jobs with due time, live countdown, cancel and reschedule; missed jobs are run or advanced on the next launch. |
| **Settings** | Provider presets, Base URL, model and vision model, temperature, DPAPI-encrypted API key, capture interval, OCR language, dry-run, confirmation preference, voice/TTS and hotkeys. |
| **Agent loop** | Perceive → plan → act → verify loop for uncertain multi-step tasks, capped at 12 steps by default and hard-capped at 25. |
| **Safety** | Non-bypassable forced confirmations, rolling 60-second rate limits, kill switch `Ctrl+Alt+Q`, dry-run mode, default-safe dialogs and structured audit logs. |
| **Voice and speech** | Offline speech-to-text with Vosk, press-to-start/press-again-to-send voice hotkey, System.Speech text-to-speech with voice and rate settings. |
| **Tray integration** | Open the app, start/stop capture, read the screen aloud, trigger/reset the kill switch or exit from the notification-area icon. |
| **Resilience** | Missing microphone, Vosk model, OCR language pack, TTS voices, brightness API or LLM are handled gracefully and explained in the log. |

## Requirements

- **OS:** Windows 10 version 2004 (build 19041) or later, or Windows 11. The project targets `net8.0-windows10.0.19041.0`.
- **SDK:** [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (or the .NET 8 Desktop Runtime to run a published build).
- **PowerShell:** Windows PowerShell 5.1 or PowerShell 7 (`pwsh`) for `execute_script` with `powershell`; `cmd` and optional `python` are also supported.
- **Optional — LLM:** an API key for OpenAI, OpenRouter, Groq or another OpenAI-compatible host, or a local server such as Ollama or LM Studio.
- **Optional — voice input:** a microphone and a Vosk model (see [Voice input and screen-reader speech](#voice-input-and-screen-reader-speech)).
- **Optional — OCR:** a Windows OCR language pack matching the screen language. UI Automation and most primitives work without it, and a warning is recorded when OCR is unavailable.
- **Optional — TTS:** at least one installed Windows SAPI voice. Without one, `speak` is skipped gracefully.

## Quick start

```bash
git clone https://github.com/samsonmusyoka/ScreenAgent.git
cd ScreenAgent

dotnet restore
dotnet build -c Release
dotnet run --project src/ScreenAgent.App -c Release
```

The build output is a Windows executable:

```text
src/ScreenAgent.App/bin/Release/net8.0-windows10.0.19041.0/ScreenAgent.exe
```

Run the test suite (xUnit):

```bash
dotnet test
```

Or target the test project and configuration explicitly:

```bash
dotnet test src/ScreenAgent.Tests/ScreenAgent.Tests.csproj -c Release
```

## First run

1. **Live Screen** opens first. Live capture starts automatically by default; click **Stop live capture** at any time. The thumbnail, active window, OCR text and UI Automation controls refresh at the configured interval.
2. Open **Settings**, pick a provider preset, paste your API key if the provider needs one, click **Save settings**, then **Test connection**. A localhost Base URL needs no key.
3. Go to **Command**, type a request such as `open youtube and search lofi beats` and press **Enter**, or press `Ctrl+Alt+Space` for voice input.
4. Inspect the **Enhanced plan (JSON)** and **Execution summary** before running powerful commands. Turn on **Dry-run mode** in Settings while experimenting.
5. Use the **Scheduler** tab to add a job, watch the countdown, or select a job to cancel or reschedule it.
6. Keep `Ctrl+Alt+Q` in mind. It kills the current plan, stops auto-scroll and speech, and clears pending schedules immediately.

## Connect an LLM

ScreenAgent speaks the OpenAI-compatible `POST /chat/completions` API. Configure it in **Settings → LLM provider**:

| Preset | Base URL | Default model | API key |
|--------|----------|---------------|---------|
| OpenAI | `https://api.openai.com/v1` | `gpt-4o-mini` | Required |
| OpenRouter | `https://openrouter.ai/api/v1` | `openai/gpt-4o-mini` | Required |
| Groq | `https://api.groq.com/openai/v1` | `llama-3.3-70b-versatile` | Required |
| Ollama (local) | `http://localhost:11434/v1` | `llama3.2` | Not required |
| LM Studio (local) | `http://localhost:1234/v1` | `local-model` | Not required |
| Custom | any OpenAI-compatible `/v1` URL | your model ID | If remote |

- **API key storage:** the key is encrypted with **Windows DPAPI (CurrentUser scope)** and written to `settings.json` only as a protected blob. It is never written to logs. The key field in Settings is a `PasswordBox` and is not redisplayed. Leave it blank and save to keep the existing key, or use **Clear saved key** to remove it.
- **Offline mode:** with no API key and a non-local Base URL, `IsConfigured` is false. ScreenAgent uses the deterministic offline parser. The status bar shows `API: Offline parser`.
- **Local endpoints:** `localhost`, `127.0.0.1`, `::1`-style loopback and `host.docker.internal` are treated as local and do not require an API key.
- **Test connection** sends a tiny chat completion through the configured Base URL and reports the reply or the error in Settings and in the log.
- **Endpoint building:** a Base URL ending in `/v1` is extended with `/chat/completions`, a URL already ending in `/chat/completions` is used as-is, and any other Base URL is extended with `/v1/chat/completions`. For custom gateways, enter the API root that should receive `/chat/completions`.
- **Settings file:** `%APPDATA%\ScreenAgent\settings.json`.

## Local AI with Ollama or LM Studio

Run a local model and skip cloud keys entirely:

```bash
# Ollama
ollama pull llama3.2
ollama pull llava          # optional vision model for click_vision
ollama serve               # usually already running after install

# LM Studio
# Start the local server from the Developer tab (default http://localhost:1234/v1)
```

Then in ScreenAgent **Settings**:

1. Choose **Ollama (local)** or **LM Studio (local)** as the provider preset.
2. Confirm the Base URL (`http://localhost:11434/v1` for Ollama, `http://localhost:1234/v1` for LM Studio).
3. Enter a model you actually have installed (for example `llama3.2` or `llava`).
4. Leave the API key blank, click **Save settings**, then **Test connection**.

If the local server is not running, the connection test fails and ScreenAgent falls back to the offline planner instead of blocking commands.

## Vision model

`click_vision` uses a multimodal model to locate an element described in natural language:

1. ScreenAgent captures the current screen as JPEG.
2. It sends the image to the configured **Vision model** through the OpenAI-compatible vision message format.
3. The model returns normalized coordinates (`0–1000`) and the executor maps them to screen pixels and clicks.
4. If the vision model is not configured, errors, or says the element is not found, the executor falls back to `click_text`, and then logs a clear failure.

Configure **Model** for planning and **Vision model** for screenshots. The default is `gpt-4o-mini` for OpenAI; for Ollama try `llava`. OCR and UI Automation do not need a vision model.

## Voice input and screen-reader speech

### Voice commands (offline STT with Vosk)

1. Download the small English Vosk model automatically:

   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\get-vosk-model.ps1
   ```

   Or download `vosk-model-small-en-us-0.15.zip` manually from [alphacephei.com/vosk/models](https://alphacephei.com/vosk/models) and extract it to:

   ```text
   %APPDATA%\ScreenAgent\models\vosk-model-small-en-us-0.15
   ```

2. Keep **Speech-to-text engine** set to `vosk` in Settings, or point **Vosk model folder** at the extracted folder (the folder containing `conf`, `am`, `graph`, etc.). Other languages use the same mechanism with a matching Vosk model.
3. Press `Ctrl+Alt+Space` to start listening. The recognized text is streamed into the command box. Press `Ctrl+Alt+Space` again to stop and send the command.
4. If the model, microphone or permission is missing, ScreenAgent explains why in the log and continues in text-only mode. Set **Speech-to-text engine** to `none` to skip loading Vosk entirely.

### Text-to-speech screen reading

- Install at least one Windows SAPI voice under **Windows Settings → Time & language → Speech**.
- Pick a **TTS voice** and **TTS rate** (`-10` to `10`) in Settings.
- Press `Ctrl+Alt+R` or use **Command → `read my screen`** (also “read the screen aloud” and “describe the screen”) to hear the current screen text.
- **Read screen aloud** is also available from the tray menu. If the screen has no readable text, ScreenAgent describes the active window and the number of visible controls instead.
- `speak` actions are used by summaries and by “read aloud” commands.

## Keyboard shortcuts

| Shortcut | Action |
|----------|--------|
| `Ctrl+Alt+Q` | **Kill switch** — fixed, cannot be changed. Aborts the current plan, stops auto-scroll and speech, and clears pending scheduled jobs. |
| `Ctrl+Alt+Space` | Start voice listening; press again to stop and send. Configurable in Settings. |
| `Ctrl+Alt+R` | Read the current screen aloud. Configurable in Settings. |
| `Enter` (Command box) | Send the command. |
| `Shift+Enter` | Insert a newline instead of sending. |

The kill switch chord is registered first. If another application already owns a configured chord, ScreenAgent logs a warning and skips it rather than silently remapping it. If `Ctrl+Alt+Q` is claimed by another process, use the **Kill switch** button in the status bar or the tray menu; close the conflicting application to restore the global hotkey.

## How commands are executed

```text
Raw command (text / voice / scheduler)
        │
        ▼
CommandEnhancer ── LLM configured? ──► strict JSON plan ──► extract, deserialize, normalize, validate
        │                                   │ failure / invalid / timeout
        └──────────────► OfflineCommandParser ◄┘
        │
        ▼
ActionPlan (intent, schedule, actions, requiresConfirmation, explanation)
        │
        ├── schedule present ──► SchedulerService (persist, countdown, fire when due)
        │
        ▼
ActionExecutor ──► SafetyGuard (forced confirmations, rate limits, kill switch)
        │          ──► WpfUserInteraction (confirmation / retry-skip-abort dialogs)
        │          ──► primitives (screen, input, windows, clipboard, files, scripts, …)
        │          ──► AgentLoopEngine (agent_loop primitive)
        │
        ▼
Structured log: every action records success, error, observedState, duration
```

- **Never refuse without decomposing.** The CommandEnhancer prompt requires an `agent_loop` goal or a `custom` PowerShell script when no direct primitive fits. If the LLM returns prose, malformed JSON or an unknown primitive, the plan is rejected and the offline parser handles the command.
- **Plans are visible.** The Command tab shows the raw command, enhanced JSON, execution summary and live log stream.
- **Dry-run first.** In dry-run mode the executor traverses the whole plan (including nested `if`/`loop`/`sequence` children), logs what it would do, never prompts, never consumes rate budget and never touches mouse, keyboard or files.
- **Agent loop caps.** `AgentLoopMaxSteps` defaults to 12. A request for more steps is clamped to the configured value, which is itself clamped to the hard ceiling of 25.

## Action schema

The canonical, complete specification of every field, example and rule lives in [system_prompt_command_enhancer.txt](system_prompt_command_enhancer.txt). It is embedded into `ScreenAgent.Core` and sent to the LLM as the system prompt, so the prompt and the executor stay in sync. A plan is always a single JSON object:

```json
{
  "intent": "open_youtube_play_lofi_volume_40",
  "schedule": null,
  "actions": [
    { "type": "open_url", "url": "https://www.youtube.com" },
    { "type": "wait", "ms": 1500 },
    { "type": "agent_loop", "goal": "search YouTube for lofi and play the first video result", "maxSteps": 8, "stopWhen": "video_playing" },
    { "type": "volume", "action": "set", "level": 40 }
  ],
  "requiresConfirmation": false,
  "explanation": "Open YouTube, play lofi and set the volume to 40."
}
```

Every action can carry the shared envelope fields `id`, `verify` (`textVisible`, `elementPresent`, `urlContains`, `timeoutMs`), `retry` (`maxAttempts`, `backoffMs`), `onFail` (`abort`, `skip`, `ask_user`) and `confirm`. `{{last}}` in `speak`, `log`, `type_text` and similar fields is replaced with the previous action's output.

| Schema group | Primitives |
|--------------|------------|
| **5.1 Planning / reasoning** | `describe_screen`, `read_screen`, `ask_llm`, `agent_loop` |
| **5.2 Navigation** | `open_url`, `search`, `navigate`, `open_tab`, `close_tab`, `bookmark` |
| **5.3 Window management** | `list_windows`, `focus_window`, `launch_app`, `close_window`, `window_state`, `switch_app`, `desktop` |
| **5.4 Mouse / pointer** | `move_mouse`, `click_at`, `click_text`, `click_vision`, `drag`, `hover`, `scroll` |
| **5.5 Keyboard / text** | `type_text`, `press_key`, `hotkey_sequence`, `select_all`, `clear_field`, `paste`, `copy`, `cut` |
| **5.6 Media playback** | `media`, `volume`, `brightness`, `play_local` |
| **5.7 Clipboard / files** | `clipboard_set`, `clipboard_get`, `file`, `open_file` |
| **5.8 Social / app actions** | `like`, `comment`, `share`, `follow`, `unfollow`, `subscribe`, `send_message` |
| **5.9 Flow control** | `wait`, `wait_for_text`, `wait_for_element`, `wait_for_url`, `if`, `loop`, `for_each_element`, `try`, `sequence`, `parallel` |
| **5.10 System / shell** | `execute_script` (`powershell`, `cmd`, `python`), `system` (`lock`, `sleep`, `shutdown`, `restart`, `logoff`, `screenshot`), `screenshot` |
| **5.11 Notification / feedback** | `speak`, `notify`, `log` |
| **5.12 Scheduling / recurrence** | Top-level `schedule` envelope (`delaySeconds`, `at`, `repeat.everySeconds`) and the in-plan `schedule` primitive |
| **5.13 Composition** | `sequence`, `parallel` and flat ordered `actions` arrays for “do A then B” |
| **5.14 Verification / self-healing** | `verify`, `retry`, `onFail` on any action |
| **5.15 Generic escape hatch** | `custom` with optional PowerShell `script` and `params` |

Examples of what the offline parser and LLM planner can turn into plans:

| You say | Plan highlights |
|---------|-----------------|
| `open youtube and search lofi beats` | `open_url` YouTube → contextual `search` on YouTube |
| `open youtube and play lofi, set volume to 40` | `open_url` → `wait` → `agent_loop` (play first video) → `volume` |
| `like the first 5 posts, one every 20 seconds` | `for_each_element` with `like` + `wait` inner actions (rate limiter still caps likes at 3 per 60 s) |
| `in 10 minutes open notepad` | Top-level `schedule.delaySeconds = 600` with `launch_app notepad.exe` |
| `every 30 minutes take a screenshot` | Recurring schedule with `repeat.everySeconds = 1800` and `screenshot` |
| `summarise what's on my screen` | `describe_screen` → `ask_llm` → `speak {{last}}` |
| `if "Sign in" is visible then click "Sign in"` | `if.condition.textVisible` → `click_text` |
| `run powershell script: Get-Date` | `execute_script` with `confirm: true` and a forced confirmation gate |
| `make me a sandwich` | `agent_loop` goal — ScreenAgent never refuses without decomposing first |

The executor rejects unknown action types, empty plans, negative retry counts and invalid `onFail` values before running anything. `confirm: false`, `requiresConfirmation: false` or turning off the Settings preference can never disable a forced category.

## Scheduling and auto-scroll

### Scheduler

- Open the **Scheduler** tab, enter a command and a delay in seconds, and click **Add scheduled command**. The command goes through the same enhancer pipeline as immediate commands and is stored with its resolved plan.
- You can also put timing in the command itself: `in 10 minutes …`, `after 2 hours …`, `at 21:30 …`, or `every 30 minutes …`. Natural scheduling is parsed by the offline parser and understood by the LLM prompt.
- Pending jobs show their due local time, a live countdown, repeat interval and “running now…” state. Select a job to cancel it or set a new delay and click **Reschedule selected**.
- Jobs persist to `%APPDATA%\ScreenAgent\jobs.json` and survive restarts. A one-shot job missed while the app was closed is due immediately on the next launch; a recurring job advances to its next future occurrence; expired or paused recurring jobs are pruned on load.
- The scheduler runs while ScreenAgent is running. It is not a Windows service. For always-on automation, keep the app running (for example, add it to your Startup apps).
- Pressing the kill switch cancels running plans and **clears all pending scheduled jobs**. A job runs through the same `ActionExecutor` and safety gates as a manual command.

### Auto-scroll

The **Auto-scroll** button on **Live Screen** continuously scrolls down in steps while:

- pausing automatically whenever user keyboard or mouse input is detected;
- stopping when two consecutive scrolls produce the same screen state (end-of-page detection);
- stopping at the safety limit of 300 scrolls or when the kill switch fires.

The interval comes from `AutoScrollIntervalMs` in `settings.json` (default `3000` ms, clamped to 500–60000).

## Safety and guardrails

ScreenAgent is intentionally powerful. These guardrails are implemented in code and cannot be removed by the LLM, a plan, or `settings.json`.

### Forced confirmations (non-bypassable)

The executor always prompts for explicit approval before:

- any action with `"confirm": true`;
- `execute_script` (PowerShell, cmd or Python);
- `custom` actions that include a `script`;
- `system` actions `lock`, `sleep`, `shutdown`, `restart`, `logoff`;
- `file` actions with `op: "delete"`;
- `send_message`, `comment`, `share`, `follow`, `unfollow`;
- any action whose confirmation the user denies — denial aborts the plan.

These gates apply even when **Ask before running plans with side effects** is turned off, even if the plan says `requiresConfirmation: false`, and even when the action says `confirm: false`. Nested forced actions inside `if`, `loop`, `for_each_element`, `try`, `sequence` or `parallel` are detected per action at runtime.

The Settings option **Ask before running plans with side effects** adds an extra plan-level confirmation for plans that open URLs, launch apps, click, type or otherwise change the desktop. It can only add prompts, never remove the forced categories.

Dialogs default to **No** / **Cancel**, so dismissing a prompt with Escape or the close button never approves an action.

### Hard-coded rate limits (rolling 60 seconds)

| Bucket | Hard ceiling | Counted actions |
|--------|--------------|-----------------|
| Total actions | **30** | Every executed leaf primitive |
| Clicks | **20** | `click_at`, `click_text`, `click_vision`, and click-like social actions |
| Likes | **3** | `like` |
| Typed characters | **400** | `type_text`, `comment`, `send_message` |
| Script executions | **2** | `execute_script`, scripted `custom` |

`settings.json` may lower these limits but values above the hard ceilings are clamped on save and again inside `SafetyGuard`. Attempts above a ceiling fail with a clear reason and abort the plan.

### Kill switch

Press `Ctrl+Alt+Q` (or click **Kill switch** in the status bar, or use the tray menu) to:

- cancel the current plan and every nested or parallel action immediately;
- cancel any pending confirmation or wait;
- stop auto-scroll and any ongoing text-to-speech;
- clear all pending scheduled jobs;
- block new commands until you click **Reset kill switch**.

The kill switch is hard-wired to `Ctrl+Alt+Q` and cannot be reconfigured. Execution uses linked cancellation tokens; tests assert plan cancellation and token propagation complete within 100 ms of the switch firing. If another application owns the chord, ScreenAgent logs the conflict and you can still use the on-screen or tray kill switch.

### Dry-run mode

Turn on **Dry-run mode** in Settings to rehearse a command safely. Dry-run:

- traverses the full action tree and logs each action it *would* run;
- marks forced actions with “would require confirmation” in the log;
- never shows confirmation dialogs, never consumes rate budget, never moves the mouse, types, opens files, runs scripts, or changes settings.

### Other protections

- **No plaintext API keys.** Keys are stored with Windows DPAPI CurrentUser encryption, are not shown again in the UI and are never written to logs.
- **No secret echo in plans.** The enhancer prompt tells the model not to embed passwords, API keys or tokens into plans.
- **Depth limits.** Plan nesting is bounded (validation rejects excessive nesting; executor enforces `MaxDepth`).
- **Agent loop nesting.** An `agent_loop` cannot spawn another `agent_loop`, and every inner action still passes through confirmations and rate limiting.
- **UAC boundary.** ScreenAgent runs at the privilege of its process. Windows UI Automation cannot drive elevated windows unless ScreenAgent is also started elevated; it does not attempt to bypass User Account Control.

## Data, configuration and logs

Everything ScreenAgent stores lives under `%APPDATA%\ScreenAgent` unless noted:

| Path | Purpose |
|------|---------|
| `settings.json` | App settings, provider URL/model, hotkeys, voice, rate limits, `DryRun`, `RequireConfirmation`. The API key is only present as a DPAPI-protected `EncryptedApiKey` value. |
| `jobs.json` | Pending scheduled jobs and their plans. |
| `logs\YYYY-MM-DD.log` | One JSON-lines log file per day. Rotates by date and stops writing at 10 MB per day (further entries remain visible in the UI only, with a warning). |
| `models\` | Optional Vosk speech models. |
| `Pictures\ScreenAgent\` | Default output folder for `screenshot` actions (`screen-yyyyMMdd-HHmmss-fff.png` under your Windows Pictures folder). |
| `screenshots\` | Reserved data folder created on startup. |

Each action log entry includes `timestampUtc`, `level`, `category`, `message`, `actionType`, `success`, `error`, `observedState` (active window, process, URL and a text excerpt) and `durationMs`. Action log levels are `info`, `warn`, `error`, `action` and `dry-run`.

## Architecture and project layout

```mermaid
flowchart LR
    U["Text / voice / scheduler"] --> E["CommandEnhancer"]
    E -->|LLM JSON| P["ActionPlan"]
    E -->|fallback| O["OfflineCommandParser"]
    P --> Q{"Schedule?"}
    Q -->|yes| S["SchedulerService"]
    Q -->|no| X["ActionExecutor"]
    S --> X
    R["ScreenReaderService<br/>GDI capture + UIA + OCR"] --> E
    X --> G["SafetyGuard + confirmations"]
    X --> PR["Primitives: input, windows,<br/>clipboard, files, scripts, media"]
    X --> AL["AgentLoopEngine<br/>perceive → plan → act → verify"]
    AL --> R
    AL --> X
    X --> L["Daily JSON-lines logs"]
```

```text
ScreenAgent.sln
├─ system_prompt_command_enhancer.txt   Full LLM system prompt and Section 5 action schema (embedded in Core)
├─ src/
│  ├─ ScreenAgent.Core/                 Framework-agnostic engine + Windows integrations
│  │  ├─ Abstractions/Interfaces.cs     IScreenStateProvider, ILlmClient, IUserInteraction, ISpeechService, IActionRunner, IScheduler
│  │  ├─ Models/ActionModels.cs         ActionPlan, PlannedAction, schema constants, PlanValidator, ActionJson
│  │  ├─ Models/ScreenState.cs          ScreenState, settings, jobs, results, log entries
│  │  └─ Services/
│  │     ├─ AgentRuntime.cs             Composition root shared by app and tests
│  │     ├─ CaptureService.cs           GDI BitBlt virtual-desktop capture, JPEG encoding, thumbnails
│  │     ├─ OcrService.cs               Windows.Media.Ocr recognition
│  │     ├─ UiAutomationService.cs      UI Automation tree, interactive elements, visible text, URL detection
│  │     ├─ ScreenReaderService.cs      Merged capture + OCR + UIA snapshots, continuous capture, 30 s history
│  │     ├─ OpenAiCompatibleClient.cs   Chat + vision completions, provider presets-facing behavior, timeouts
│  │     ├─ OfflineCommandParser.cs     Deterministic natural-language → action plan parser
│  │     ├─ CommandEnhancer.cs          LLM JSON plan with validation and offline fallback
│  │     ├─ ActionExecutor*.cs          Policy, guardrails, retries, verification, all primitives
│  │     ├─ AgentLoopEngine.cs          Bounded perceive → plan → act → verify loop
│  │     ├─ SafetyGuard.cs              Forced confirmations, hard rate caps, kill switch token
│  │     ├─ SchedulerService.cs         Persistent one-shot/recurring jobs
│  │     ├─ AutoScrollService.cs        Pause-on-input, end-of-page-aware auto-scroll
│  │     ├─ InputService.cs             SendInput mouse/keyboard, clipboard, media keys, volume, brightness
│  │     ├─ WindowService.cs            Enumerate/focus/launch/close/state windows
│  │     ├─ VoiceService.cs             Vosk offline speech recognition
│  │     ├─ SpeechService.cs            System.Speech text-to-speech
│  │     ├─ SettingsService.cs          JSON settings + DPAPI key protection
│  │     ├─ AppPaths.cs                 Data paths + LogService (daily, 10 MB cap)
│  │     └─ NativeMethods.cs / KeyChord.cs  Win32 interop and chord parsing
│  ├─ ScreenAgent.App/                  .NET 8 WPF desktop app (MVVM)
│  │  ├─ App.xaml(.cs)                  Composition root, tray, global hotkeys, dialog service, lifecycle
│  │  ├─ MainWindow.xaml(.cs)           Four tabs: Live Screen, Command, Scheduler, Settings
│  │  ├─ ViewModels/                    MainViewModel, SettingsViewModel, commands
│  │  └─ Services/                      GlobalHotkeyService, TrayIconService, WpfUserInteraction
│  └─ ScreenAgent.Tests/                xUnit tests (58 tests)
│     ├─ OfflineCommandParserTests.cs   Parser coverage, agent_loop fallback, schedules, forced actions
│     ├─ CommandEnhancerTests.cs        LLM JSON extraction/validation and offline fallback
│     ├─ ActionPlanTests.cs             JSON round-trip, schema validation, extension data
│     ├─ ActionExecutorTests.cs         Dry-run, confirmations, retries, flows, kill-switch latency
│     ├─ SchedulerServiceTests.cs       One-shot/recurring timing, persistence, kill clearing
│     ├─ AgentLoopEngineTests.cs        Step cap (configured + hard 25), stop conditions, offline mode
│     ├─ SafetyGuardTests.cs            Forced categories, rate buckets, kill/reset
│     └─ SettingsServiceTests.cs        DPAPI round-trip, no plaintext on disk, limit clamping
├─ scripts/get-vosk-model.ps1           Downloads the default Vosk model
└─ .github/workflows/ci.yml             Windows CI: build + test on push and pull request
```

**Dependencies:** `FlaUI.Core`, `NAudio`, `System.Drawing.Common`, `System.Management`, `System.Security.Cryptography.ProtectedData`, `System.Speech`, `Vosk`. The WPF app uses built-in WPF plus WinForms `NotifyIcon` for the tray icon. Tests use xUnit.

**Frameworks:** .NET 8, WPF, Windows UI Automation, WinRT `Windows.Media.Ocr` and `Windows.Graphics.Imaging`, Win32 P/Invoke, SendInput, NAudio, System.Speech and Vosk.

## Troubleshooting

| Symptom | What to check |
|---------|---------------|
| `You must install .NET to run this application` when double-clicking the built `.exe` | Install the .NET 8 SDK (or .NET 8 Desktop Runtime). If you installed the SDK somewhere custom, set `DOTNET_ROOT` to that folder, or run `dotnet run --project src/ScreenAgent.App -c Release`. |
| Settings → Test connection fails with 401/403 | Re-enter the API key, save, and make sure the provider preset matches the Base URL and model. For OpenRouter/Groq use their exact Base URL and a model your key can access. |
| Test connection fails with connection refused on Ollama/LM Studio | Start the local server (`ollama serve`, or LM Studio's local server), confirm the port in the Base URL, and verify the model is downloaded (`ollama list`). |
| Commands return “offline parser” plans instead of LLM plans | The status bar shows `API: Offline parser` when no key is configured for a remote URL. Save a key or point Base URL at `http://localhost:11434/v1`. Check the log for LLM errors and any “using offline parser” warning. |
| OCR preview is empty or says OCR is unavailable | Install the Windows OCR language pack for the screen language in **Settings → Time & language → Language & region**, then restart ScreenAgent. UI Automation controls and most commands still work without OCR. |
| UI Automation cannot see controls in an app | Some apps expose limited accessibility. Run ScreenAgent at the same elevation as the target app (for example, both normal or both elevated). Games and custom-drawn UIs may need `click_vision` with a vision model. |
| Voice says “model not found” or microphone is unavailable | Run `powershell -ExecutionPolicy Bypass -File scripts\get-vosk-model.ps1`, confirm the model folder contains `conf`, `am` and `graph`, check Windows microphone privacy settings, and make sure **Speech-to-text engine** is `vosk`. Text commands need none of this. |
| TTS does not speak | Install a Windows SAPI voice in **Settings → Time & language → Speech**. Check the log for a `speech` warning; `speak` actions are skipped when TTS is unavailable. |
| `Ctrl+Alt+Q` does nothing | The log records `Hotkey KILL 'Ctrl+Alt+Q' could not be registered` when another process owns the chord. Close the conflicting app, or use the **Kill switch** button in the status bar or tray. Voice/read-aloud hotkeys can be changed in Settings; the kill switch is fixed. |
| Automation clicks the wrong place or types into the wrong window | Run with dry-run first and check the plan. Prefer `click_text` over guessed coordinates. Keep display scaling consistent; ScreenAgent is PerMonitorV2 DPI-aware. Confirm the target window is focused before typing. |
| Brightness action fails | Brightness uses WMI (`WmiMonitorBrightnessMethods`), which many external monitors do not support; it typically works on laptop displays. |
| A forced confirmation appears even though confirmations are turned off | That is expected. Scripts, scripts in `custom`, system power actions, file deletes, messages, comments, shares, follows/unfollows and `confirm: true` actions always require confirmation. |
| Scheduled jobs did not run while the app was closed | The scheduler runs inside the app, not as a Windows service. Missed one-shot jobs run on the next launch; recurring jobs advance to the next occurrence. |
| Log shows “Daily log cap of 10 MB reached” | The day’s log reached its safety cap; entries are still shown in the app’s log stream, and file logging resumes the next day. |
| Build fails on non-Windows | This is a Windows-only WPF app targeting `net8.0-windows10.0.19041.0`. Build and test on Windows 10/11 or a Windows CI runner. |

More diagnostic detail is in `%APPDATA%\ScreenAgent\logs\` and in the **Execution log stream** on the Command tab.

## Limitations

- **Windows only.** WPF, UI Automation, Windows.Media.Ocr, DPAPI, SendInput, SAPI and WMI are Windows-specific.
- **Best-effort UI understanding.** OCR and UI Automation cannot read every custom-drawn surface, game or secure desktop. Agent loops and vision clicking help, but multi-step UI tasks can still fail when layouts change. Every action is logged so you can inspect and retry.
- **Social actions are automation helpers.** `like`, `comment`, `share`, `follow` and similar primitives click or type through the visible UI; they do not call private platform APIs, and they depend on the site’s layout and your logged-in session.
- **Rate limits and confirmations are intentionally restrictive.** Likes are capped at 3 per 60 seconds and scripts at 2 per 60 seconds by default and cannot be raised.
- **Voice model not bundled.** Vosk model files are large; download a model separately. Text commands and TTS work without it.
- **Scheduler is in-process.** Jobs fire only while ScreenAgent is running.
- **LLM quality and cost vary.** Cloud providers bill per token; local models depend on your hardware. ScreenAgent sends a compact screen state (active window, URL, excerpted visible text and interactive elements) to the configured LLM only when a command is enhanced or an agent loop step runs.
- **No UAC bypass.** ScreenAgent respects Windows security boundaries.

## Contributing

Issues and pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md) for build/test steps, coding conventions and the safety rules that changes must preserve. Good first contributions include new offline parser patterns, parser/executor tests, accessibility polish, documentation fixes and provider compatibility improvements.

If you find a security problem, please follow [SECURITY.md](SECURITY.md) instead of opening a public issue.

## Security

- Do not commit API keys, tokens, personal logs or screenshots.
- Report vulnerabilities privately through GitHub’s security advisory flow for this repository (see [SECURITY.md](SECURITY.md)).
- Remember that ScreenAgent can run PowerShell scripts and control your desktop when you approve it. Only run plans and prompts you understand, and keep dry-run mode on while learning.

## License

MIT © 2026 ScreenAgent contributors. See [LICENSE](LICENSE).

---

**Keywords:** open-source Windows desktop AI agent, computer-use agent, desktop automation, AI screen reader, OCR, UI Automation, voice assistant, offline speech recognition (Vosk), text-to-speech, LLM action planner, OpenAI, OpenRouter, Groq, Ollama, LM Studio, WPF, .NET 8, C#, scheduled desktop automation, accessibility tool, robot helper.

