<div align="center">

<p>
  <img src="./assets/logo.png" alt="AI-Translate Logo" width="128" />
</p>

<h1>AI-Translate</h1>

**English** | [**简体中文**](./README_ZH.md)

<p>A cross-platform, <strong>macOS Bob-style</strong> AI translation desktop application built with <strong>.NET 10</strong> and <strong>Avalonia UI</strong>, featuring a unified multi-provider LLM Hub.</p>

<p>
  <a href="./LICENSE"><img alt="License: MIT" src="https://img.shields.io/badge/License-MIT-blue.svg" /></a>
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10.0-512BD4" />
  <img alt="Avalonia UI" src="https://img.shields.io/badge/UI-Avalonia%2011-8B5CF6" />
</p>

</div>

## Highlights

- **Unified LLM Hub (11 Built-in Providers + Custom)**:
  - **Native Protocols**: Google Gemini (`streamGenerateContent`), Anthropic Claude (`Messages API`), OpenAI (`Chat Completions` & `Responses API`), Ollama (local model discovery).
  - **One-Click OpenAI-Compatible Presets**: DeepSeek, Qwen (DashScope), Doubao (Volcengine Ark), SiliconFlow, OpenRouter, Groq, Zhipu GLM, plus custom endpoints.
- **Built for AI Translation**:
  - Parallel multi-model streaming cards with latency (`ms`) and token usage metrics.
  - Automatic reasoning-model `<think>` / `reasoning_content` / Gemini `thought` separation with collapsible thinking chips and pure one-click translation copy.
  - Scene prompts (`Translate`, `Academic`, `Polish`, `Explain`) and customizable **Glossary** injection.
  - Offline language detection with Bob-style auto-flip (`zh-CN ⇄ en`, customizable).
  - Shared API keys for VLM screenshot OCR / 1-step image translation (single primary VLM selector).
- **macOS Bob-Style Cross-Platform UI**:
  - Built on Avalonia UI (`Light` / `Dark` adaptive `BobDesignTokens`) with runtime `zh-CN` / `en-US` switching and 1-step onboarding.
  - Designed for Windows, macOS, and Linux desktop installers (M3) and future mobile sharing the same `.NET 10` Core + LLM + UI layers (M4).

## Quick Start

**Prerequisites**: [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

```powershell
# Run the full Core + LLM + UI test suite
dotnet test src/AITranslate/AITranslate.slnx

# Launch the Bob-style Avalonia desktop app
dotnet run --project src/AITranslate/AITranslate.Desktop/AITranslate.Desktop.csproj
```

## Roadmap

- [x] **M1**: MIT compliance & tribute foundation, zero-OS-dependency `AITranslate.Core` & unified `AITranslate.LLM` Hub (4 protocols, 11 presets, reasoning splitter, parallel pipeline, SQLite history)
- [x] **M2**: macOS Bob-style Avalonia UI (`MainWindow`, `ResultCard`, 6-tab `SettingsWindow`, 1-step Onboarding, `HistoryWindow`, Light/Dark themes, `zh-CN`/`en-US` i18n)
- [x] **M3**: Windows / macOS / Linux native system integration (global hotkeys, hotkey text selection, OS offline TTS, VLM screenshot translate, OS secure key storage, GitHub Actions `.exe` / `.dmg` / `.AppImage` / `.deb` installers)
- [ ] **M4**: Android (`.apk`) & iOS (`.ipa`) mobile targets sharing `Core`, `LLM`, and `UI`

## Acknowledgments & Tribute

**AI-Translate** is inspired by and derived from the open-source project [**STranslate**](https://github.com/STranslate/STranslate), created by [**zggsong**](https://github.com/zggsong) under the MIT License.

We extend our sincere gratitude to `zggsong` and all `STranslate` contributors for their outstanding work. See [ACKNOWLEDGMENTS.md](./ACKNOWLEDGMENTS.md) for full attribution details.

## License

Released under the [MIT License](./LICENSE).
- Original work: `Copyright © 2022 zggsong zggsong@foxmail.com`
- AI-Translate derivative work: `Copyright © 2026 EI-robot (AI-Translate)`
