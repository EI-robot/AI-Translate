<div align="center">

<p>
  <img src="./assets/logo.png" alt="AI-Translate Logo" width="128" />
</p>

<h1>AI-Translate</h1>

[**English**](./README.md) | **简体中文**

<p>一款基于 <strong>.NET 10</strong> 与 <strong>Avalonia UI</strong> 打造的跨平台、<strong>macOS Bob 风格</strong>多模型 AI 翻译桌面工具，内置统一大模型接入中心（LLM Hub）。</p>

<p>
  <a href="./LICENSE"><img alt="License: MIT" src="https://img.shields.io/badge/License-MIT-blue.svg" /></a>
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10.0-512BD4" />
  <img alt="Avalonia UI" src="https://img.shields.io/badge/UI-Avalonia%2011-8B5CF6" />
</p>

</div>

## 核心特性

- **开箱即用的统一大模型生态（11 家内置厂商 + 自定义）**：
  - **原生协议支持**：Google Gemini（`streamGenerateContent`）、Anthropic Claude（`Messages API`）、OpenAI（`Chat Completions` 与 `Responses API`）、Ollama 本地模型自动发现。
  - **一键预设兼容厂商**：DeepSeek、通义千问（DashScope）、豆包（火山方舟）、硅基流动（SiliconFlow）、OpenRouter、Groq、智谱 GLM，并支持添加任意自定义中转站。
- **为 AI 翻译深度优化的体验**：
  - 多模型并行流式翻译卡片，实时展示耗时（`ms`）与 Token 用量。
  - 自动分离 DeepSeek-R1 / Gemini Thinking 等推理模型的 `<think>` / `reasoning_content` / `thought` 思考过程，支持折叠展示与一键复制纯净译文。
  - 内置场景化 Prompt 胶囊（`翻译` / `学术` / `润色` / `解释`）与自定义专业**术语表（Glossary）**自动注入。
  - 离线语种检测 + Bob 式双向互翻（默认 `简体中文 ⇄ English`，可自定义）。
  - 视觉大模型截图 OCR / 一步截图翻译直接复用同一套厂商和 API Key（单选默认视觉模型）。
- **macOS Bob 风格跨平台界面**：
  - 基于 Avalonia UI 构建浅/深色自适应 `BobDesignTokens`，支持无重启实时切换 `简体中文 / English` 与首次启动 1 步快速引导。
  - 面向 Windows / macOS / Linux 原生安装包（M3）以及后续共享核心与 UI 的移动端（M4）。

## 快速开始

**环境要求**：[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

```powershell
# 运行全量 Core + LLM + UI 单元测试
dotnet test src/AITranslate/AITranslate.slnx

# 启动 Bob 风格 Avalonia 桌面程序
dotnet run --project src/AITranslate/AITranslate.Desktop/AITranslate.Desktop.csproj
```

## 开发路线图

- [x] **M1**：MIT 合规与原作者致敬骨架、零平台依赖 `AITranslate.Core` 与统一 `AITranslate.LLM` 引擎（4 套协议、11 家厂商预设、`<think>` 思考分离器、并行翻译管线、SQLite 历史）
- [x] **M2**：macOS Bob 风格 Avalonia UI（主悬浮窗、`ResultCard`、6 标签设置窗、1 步首次引导、历史记录窗、浅/深色主题与中英双语）
- [x] **M3**：Windows / macOS / Linux 原生系统集成（全局热键、快捷键划词取词、系统离线 TTS、截图 VLM 翻译、系统安全密钥存储、GitHub Actions 自动打包 `.exe` / `.dmg` / `.AppImage` / `.deb`）
- [ ] **M4**：Android（`.apk`）与 iOS（`.ipa`）移动端适配，复用 `Core`、`LLM` 与 `UI`

## 致谢与致敬

**AI-Translate** 灵感源自并衍生自开源项目 [**STranslate**](https://github.com/STranslate/STranslate)（MIT License），谨向原作者 [**zggsong**](https://github.com/zggsong) 及所有 `STranslate` 社区贡献者致以诚挚感谢与敬意！详见 [ACKNOWLEDGMENTS.md](./ACKNOWLEDGMENTS.md)。

## 开源协议

本项目沿用 [MIT License](./LICENSE) 开源：
- 原项目版权：`Copyright © 2022 zggsong zggsong@foxmail.com`
- AI-Translate 衍生版权：`Copyright © 2026 EI-robot (AI-Translate)`
