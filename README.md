<p align="center">
  <img src="assets/banner.svg" alt="Coteams" width="880" />
</p>

<h1 align="center">Coteams</h1>

<p align="center">
  Local-first .NET 10 meeting copilot for Microsoft Teams with per-process audio capture, on-device speech-to-text, and ADR-grounded feedback.
</p>

<p align="center">
  <a href="https://github.com/AlPeFe/coteams/actions/workflows/ci.yml"><img src="https://github.com/AlPeFe/coteams/actions/workflows/ci.yml/badge.svg" alt="CI" /></a>
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10" />
  <img src="https://img.shields.io/badge/Platform-Windows%20%26%20Linux-0A66C2" alt="Windows and Linux" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-Apache--2.0-1F7A53" alt="License: Apache-2.0" /></a>
  <img src="https://img.shields.io/badge/STT-Cohere%20Transcribe%202%20Nano-24292F" alt="STT: Cohere Transcribe 2 Nano" />
</p>

## Why Coteams

Most meeting assistants join the call as a visible bot or stream system audio to third-party cloud transcribers. Coteams runs locally on Windows and Linux laptops without a dedicated GPU (tested on AMD Ryzen 5 PRO) inside a single .NET 10 runtime.

- **Bot-free per-process capture (Desktop & PWA).** On Windows 10/11, native WASAPI Process Loopback (`ActivateAudioInterfaceAsync` with `PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE`) captures audio from either native `ms-teams.exe` or a Microsoft Teams Browser PWA window (Edge, Chrome, Brave, Firefox) into a `Remote` (`Otros`) channel. On Linux—where Microsoft Teams runs as a browser PWA—PipeWire (`pw-record`) or PulseAudio (`parec`) isolates the specific Teams PWA `sink-input` stream so other browser tabs do not bleed in. Your microphone records in parallel on a `Local` (`Yo`) channel for clean two-channel diarization.
- **Configurable speech-to-text (local default or external API).** Out of the box, audio chunks of 4 to 12 seconds are segmented with Silero VAD v5 ONNX (`Microsoft.ML.OnnxRuntime`, with an RMS fallback) and transcribed locally by [CrispASR](https://github.com/CrispStrobe/CrispASR) running `Cohere Transcribe 2 Nano Q5_K` (~339 MB, best accuracy on dev jargon, meetings, calls, and Spanish). From Settings you can also download and switch to **NVIDIA Parakeet TDT 0.6B v3** (4× faster on CPU, 25 European languages) or an external OpenAI-compatible STT API (OpenAI Whisper, Mistral Voxtral, Groq, or custom).
- **In-app LLM provider setup & dual switchable roles.** Configure OpenCode, Mistral, OpenAI, DeepSeek, Ollama, or any OpenAI-compatible endpoint directly in Settings (persisted to `.env`). Switch between `Transcriber` and `Participant` mid-meeting. `Transcriber` produces rolling summaries every 3 minutes, drafts short replies for Teams chat, and exports Markdown minutes. `Participant` loads your local Architecture Decision Records (`*.md`) and cites `ADR-XXXX` IDs to rebut weak claims, give technical opinions, flag architectural drift, and propose new ADRs.
- **Live notebook & contextual AI.** Take manual notes (`Mis notas`, auto-saved) directly alongside the live rolling summary and transcript. Highlight any word, phrase, or transcript segment to trigger **Contexto IA** (`F1`) for instant explanation grounded in the conversation, your notes, and local ADRs.
- **Starred transcript, speaker renaming & speaker ID.** Star key transcript moments (`★`), filter to starred quotes, rename any speaker inline (single line or all occurrences), or run **Identificar hablantes** to infer speaker names from conversational cues.
- **Editable minutes, full transcript & importance heatmap.** Switch to **Borrador y acta** to edit Markdown minutes directly or export the full speaker-attributed transcript. Open **Mapa de calor** to inspect a visual intensity timeline and ranked topics (decisions, risks, actions, and ADR references).
- **Back-to-back & parallel sessions.** Going straight from one Teams call to the next? Click **Siguiente sesión** to close the current meeting (automatically generating its final minutes in the background in parallel) and immediately route live audio into the next session without dropping capture. Inspect earlier meetings, run AI follow-ups, or open a second window (`/?meeting=<id>`) side by side while the active meeting keeps recording undisturbed.

## Interface preview

| Light mode | Dark mode |
| :---: | :---: |
| ![Coteams light desktop UI](docs/screenshots/desktop-light.png) | ![Coteams dark desktop UI](docs/screenshots/desktop-dark.png) |

<p align="center">
  <img src="docs/screenshots/desktop-heatmap.png" alt="Coteams importance heatmap with intensity timeline and ranked key topics" width="840" />
</p>

## Architecture

```mermaid
flowchart LR
  Teams["Microsoft Teams audio\n(Windows WASAPI / Linux PipeWire)"] -->|"Remote (Otros)"| Capture["AudioCaptureManager\n+ Resampler (16 kHz mono)"]
  Mic["Local microphone"] -->|"Local (Yo)"| Capture
  Capture --> VAD["VadChunker\n(Silero VAD ONNX, 4 to 12 s)"]
  VAD -->|"WAV HTTP POST"| STT["CrispASR (local C++)\nCohere Transcribe 2 Nano GGUF"]
  STT --> Engine["MeetingEngine (.NET 10)\nASP.NET Core + WebSocket"]
  ADRs["Local ADR Markdown folder\n(full inject or BM25 top-K)"] --> Engine
  Engine <--> SQLite["SQLite WAL\n(./data)"]
  Engine <-->|"OpenAI-compatible SSE"| LLM["OpenCode / Mistral /\nDeepSeek / Ollama / LiteLLM"]
  Engine <-->|"WS + REST + SSE"| UI["Local Web UI\n127.0.0.1:8765"]
```

## Quickstart

### Windows (Ryzen / x86_64)

Requirements: Windows 10/11 (20H1 or later) and [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
# 1. Download CrispASR (CPU AVX2) + Cohere Transcribe 2 Nano Q5_K (~339 MB) + Silero VAD + publish Release binary
.\scripts\setup.ps1

# Optional: use Vulkan (AMD Radeon iGPU), Q8_0 (~504 MB), or Parakeet v3 (~674 MB, 4x faster, 25 EU languages)
.\scripts\setup.ps1 -Backend vulkan -Quant q8_0
.\scripts\setup.ps1 -Model parakeet -Quant q8_0

# 2. Configure your OpenAI-compatible LLM provider and ADR folder in .env
notepad .env

# 3. Start local CrispASR + .NET 10 server + Edge side window (--app mode)
.\scripts\start.ps1
```

### Linux (PipeWire / PulseAudio)

Requirements: [.NET 10 SDK](https://dotnet.microsoft.com/download), `curl`, and `pipewire-utils` (`pw-record`) or `pulseaudio-utils` (`pactl`, `parec`).

```bash
chmod +x scripts/setup.sh scripts/start.sh

# 1. Download CrispASR + Cohere Transcribe 2 Nano Q5_K (~339 MB) + Silero VAD + publish Release binary
./scripts/setup.sh

# Optional: choose backend (auto | cpu | avx512 | vulkan), model (cohere | parakeet), and quantization
./scripts/setup.sh --backend auto --model cohere --quant q5_k
./scripts/setup.sh --model parakeet --quant q8_0

# 2. Configure your LLM provider and ADR folder in .env
$EDITOR .env

# 3. Start local CrispASR + .NET 10 server + app window
./scripts/start.sh
```

### CLI commands

After setup finishes, run diagnostics or launch the server directly from the published binary:

```bash
# Inspect CrispASR health, loaded ADRs, LLM settings, and .NET runtime
./publish/Coteams check

# List detected Teams processes and audio capture devices as JSON
./publish/Coteams list-audio

# Run the HTTP, SSE, and WebSocket server without opening a browser window
./publish/Coteams serve --host 127.0.0.1 --port 8765
```

On Windows, invoke `.\publish\Coteams.exe` with the same subcommands.

## Live shortcuts

Once the meeting starts in Microsoft Teams, select `Transcriber` or `Participant` in the UI (`http://127.0.0.1:8765`) and click **Escuchar**.

| Key | Action | Output |
| :--- | :--- | :--- |
| `F1` | Contextual AI (`Contexto IA`) | Explains a highlighted phrase, note, or transcript segment grounded in the call, your notes, and relevant `ADR-XXXX` records. |
| `F2` | Draft chat reply | Concise message ready to paste into the Teams meeting chat. |
| `F3` | Rolling summary | Refreshes the in-place meeting summary on demand. |
| `F5` | Editable draft & minutes | Full Markdown minutes in **Borrador y acta**, including ADR impact and proposed new ADRs in `Participant` mode. |

Export any session from the toolbar to download Markdown minutes with the full transcript (also written to `./exports/`).

## Configuration

You can configure both **STT** (local Cohere Transcribe 2 Nano with one-click in-app download, or external OpenAI / Mistral / Groq / custom STT APIs) and **LLM** (OpenCode, Mistral, OpenAI, DeepSeek, Ollama, or custom OpenAI-compatible endpoints) directly inside **Ajustes** in the UI—changes are saved automatically to `.env`. You can also copy `.env.example` to `.env` manually.

### LLM provider presets

| Provider | `LLM_BASE_URL` | Example `LLM_MODEL` | API key |
| :--- | :--- | :--- | :--- |
| OpenCode | `https://opencode.ai/zen/v1` | Your configured model ID | `LLM_API_KEY` required |
| Mistral | `https://api.mistral.ai/v1` | `mistral-small-latest` | `LLM_API_KEY` required |
| DeepSeek | `https://api.deepseek.com/v1` | `deepseek-chat` | `LLM_API_KEY` required |
| Ollama (local) | `http://127.0.0.1:11434/v1` | `qwen2.5:7b` | Leave empty |
| LiteLLM proxy | `http://127.0.0.1:4000/v1` | Proxy model alias | Proxy key |

### Environment variables

| Variable | Default | Purpose |
| :--- | :--- | :--- |
| `LLM_BASE_URL` | `https://api.mistral.ai/v1` | OpenAI-compatible `/chat/completions` base URL. |
| `LLM_API_KEY` | `your_api_key_here` | Bearer token for remote providers (optional for local `127.0.0.1` endpoints). |
| `LLM_MODEL` | `mistral-small-latest` | Default model for live actions and rolling summaries. |
| `LLM_DEEP_MODEL` | *(empty)* | Optional heavier model for final minutes (`F5`). Falls back to `LLM_MODEL`. |
| `STT_URL` | `http://127.0.0.1:8081` | Local CrispASR server or external OpenAI-compatible `/v1` STT endpoint. |
| `STT_API_KEY` | *(empty)* | Optional Bearer token when using an external STT API (OpenAI, Mistral, Groq). |
| `STT_MODEL` | `cohere-transcribe-2-nano-q5_k.gguf` | Local GGUF filename (`cohere-transcribe-2-nano-q5_k.gguf`, `parakeet-tdt-0.6b-v3-q8_0.gguf`) or remote STT model ID. |
| `STT_LANGUAGE` | `auto` | Spoken language hint (`auto`, `es`, `en`, `fr`, `de`, `pt`, `it`). |
| `STT_TRANSCRIPT_MODE` | `clean` | `clean` strips filler words; `verbatim` keeps raw phrasing. |
| `CRISPASR_MODEL_PATH` | `./models/cohere-transcribe-2-nano-q5_k.gguf` | Local GGUF model path managed by setup scripts or in-app downloader. |
| `CRISPASR_THREADS` | `4` | CPU worker threads for CrispASR. |
| `TEAMS_PROCESS_NAME` | `auto` | `auto` detects Microsoft Teams Desktop (`ms-teams.exe`) and Teams PWA (Edge/Chrome/Brave/Firefox) on Windows & Linux. |
| `AUDIO_REMOTE_MODE` | `process` | Remote capture source: `process`, `device` (VB-Cable or monitor), or `mock`. |
| `VAD_MIN_SPEECH_SEC` | `4.0` | Minimum speech window before splitting on a pause. |
| `VAD_MAX_CHUNK_SEC` | `12.0` | Maximum audio chunk length sent to STT. |
| `DEFAULT_ROLE` | `participant` | Initial role on startup (`transcriber` or `participant`). |
| `ADR_DIR` | `./docs/adr` | Directory scanned recursively for ADR Markdown files. |
| `ADR_FULL_INJECT_MAX_CHARS` | `48000` | Injects all ADRs below this threshold; switches to compact index plus BM25 top-K above it. |
| `ROLLING_SUMMARY_INTERVAL_SEC` | `180` | Automatic rolling summary cadence in seconds (`0` disables it). |
| `APP_HOST` / `APP_PORT` | `127.0.0.1` / `8765` | Local bind address and port for the web UI and API. |

## Architecture decision records

The repository ships with four ADRs in [`docs/adr/README.md`](docs/adr/README.md). They document the design and are loaded by default so you can test `Participant` mode immediately.

- [ADR-0001](docs/adr/architecture/0001-local-stt-cohere-transcribe-2-nano-via-crispasr.md): Local STT with Cohere Transcribe 2 Nano via CrispASR.
- [ADR-0002](docs/adr/architecture/0002-per-process-audio-capture-and-two-channel-diarization.md): Per-process audio capture and two-channel (`Otros` / `Yo`) diarization.
- [ADR-0003](docs/adr/backend-api/0003-dual-role-copilot-and-adr-context-retrieval.md): Dual roles (`Transcriber` / `Participant`) and ADR retrieval.
- [ADR-0004](docs/adr/architecture/0004-dotnet-csharp-single-runtime-and-native-wasapi.md): Single .NET C# runtime and native WASAPI Process Loopback.

## Development

```bash
dotnet build Coteams.sln --configuration Release
dotnet test Coteams.sln --configuration Release --no-build
```

## Contributing and license

Issues and pull requests are welcome. Before opening a PR, run `dotnet build -warnaserror` and `dotnet test`, and keep `scripts/setup.sh --dry-run` passing.

Licensed under the [Apache License 2.0](LICENSE).
