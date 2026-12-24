# Changelog

All notable changes to **AI-Translate** will be documented in this file.

## [v0.1.0] - 2026-12-24

Initial cross-platform desktop release of **AI-Translate** (`.NET 10` + `Avalonia UI`).

### M1: Compliance Foundation, Core Domain & Unified LLM Hub
- Established MIT license compliance and attribution to the original `STranslate` project (`LICENSE`, `ACKNOWLEDGMENTS.md`).
- Built zero-OS-dependency `AITranslate.Core` with JSON config persistence, offline language detection, Bob-style bidirectional auto-flip (`zh-CN ⇄ en`), glossary matching, and SQLite translation history (`AITranslate.Core.History`).
- Implemented unified `AITranslate.LLM` Hub supporting 4 native/compatible protocols (OpenAI Chat Completions & Responses API, Google Gemini `streamGenerateContent`, Anthropic Claude `Messages API`, Ollama local discovery) and 11 built-in provider presets + custom endpoints.
- Added parallel multi-model streaming translation pipeline, latency/token metrics, and automatic reasoning-model `<think>` / `reasoning_content` / Gemini `thought` separation.

### M2: macOS Bob-Style Cross-Platform Avalonia UI
- Built Avalonia 11 desktop UI (`AITranslate.UI` & `AITranslate.Desktop`) with Light/Dark adaptive `BobDesignTokens` and runtime `zh-CN` / `en-US` localization.
- Implemented `MainWindow` with scene prompt capsules (`Translate`, `Academic`, `Polish`, `Explain`), parallel streaming `ResultCard`s, collapsible reasoning chips, and pure one-click translation copy.
- Added 6-tab `SettingsWindow`, 1-step `OnboardingView`, and searchable/pinnable `HistoryWindow`.

### M3: Native Desktop OS Integration & Cross-Platform Installers
- Implemented platform adapters for Windows, macOS, and Linux: global hotkeys, hotkey text selection capture, native offline TTS orchestrator, VLM screenshot region translation, and OS secure API key storage (Windows DPAPI, macOS Keychain, Linux Secret Service).
- Added system tray integration, background hide-to-tray behavior, and clean OS logout / `Cmd+Q` shutdown handling.
- Added automated GitHub Actions CI & tag-driven release packaging pipeline producing Windows (`.exe` / portable `.zip`), macOS (`.dmg` for `arm64` & `x64`), and Linux (`.deb` & `.AppImage`) installers.
