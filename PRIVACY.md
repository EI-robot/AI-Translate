# Privacy Policy (隐私政策)

**Last Updated: 2026-12-24**

**AI-Translate** respects your privacy and is designed as a local-first desktop application. This policy explains how AI-Translate handles your configuration, credentials, history, and translation requests.

## 1. Local-Only Data Storage

- **No Telemetry or Tracking**: AI-Translate does **not** collect, upload, or sell any personal data, usage analytics, crash telemetry, or advertising identifiers.
- **Configuration & Glossary**: Application settings, provider presets, scene prompts, and glossaries are stored locally on your device (`config.json`).
- **Translation History**: Translation history is stored locally in an SQLite database (`history.db`) on your device. You can search, pin, or clear your history at any time.
- **OS Secure Credential Storage**: Provider API keys are stored using your operating system's native secure storage rather than plaintext in `config.json`:
  - **Windows**: DPAPI (`ProtectedData`)
  - **macOS**: macOS Keychain (`/usr/bin/security`)
  - **Linux**: Secret Service / `libsecret` (`secret-tool`) with local fallback when unavailable

## 2. Direct User-Configured LLM API Calls

- When you run a text or screenshot translation, AI-Translate sends the selected text or captured image **directly** from your device to the LLM provider endpoint(s) that **you explicitly configured and enabled** (such as OpenAI, Google Gemini, Anthropic Claude, DeepSeek, Qwen, Doubao, SiliconFlow, OpenRouter, Groq, Zhipu GLM, Ollama, or your custom endpoint).
- AI-Translate does **not** route your translation traffic through any AI-Translate relay server.
- For local providers such as **Ollama**, all inference stays strictly on your machine or local network.
- Any data sent to a third-party cloud LLM provider is governed by that provider's own privacy policy and terms of service.

## 3. Offline System Capabilities

- Language detection runs locally offline.
- Text-to-Speech (TTS) uses your operating system's native offline speech synthesizer (`System.Speech` / PowerShell on Windows, `say` on macOS, `espeak-ng` / `espeak` / `spd-say` on Linux) when available.

## 4. Policy Updates

- Changes to this Privacy Policy will be published by updating this `PRIVACY.md` file in the repository.

## 5. Contact

If you have questions or privacy concerns regarding AI-Translate, please open an issue on GitHub:

- GitHub Issues: https://github.com/EI-robot/AI-Translate/issues
