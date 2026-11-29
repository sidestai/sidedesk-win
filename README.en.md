# SideDesk

[![CI](https://github.com/gozhhu/sidedesk-win/actions/workflows/verify.yml/badge.svg)](https://github.com/gozhhu/sidedesk-win/actions/workflows/ci.yml)

**English** | [中文](README.md)

A Windows desktop sidebar tool: AppBar-docked side panel + sticky notes / to-dos / data dashboards / AI assistant / cloud drives (S3/WebDAV/Baidu) + a plugin system.
See [docs/product-and-developer-docs.md](docs/product-and-developer-docs.md) for the product introduction (Chinese; quick tour in its Appendix A).

## 界面截图

| 云盘 | 便签 |
|:---:|:---:|
| <img src="docs/images/cloud-storage.png" width="420" alt="云盘设置"> | <img src="docs/images/notes.png" width="420" alt="便签与更新说明"> |

| 文件 | AI 助手 |
|:---:|:---:|
| <img src="docs/images/files.png" width="420" alt="文件面板与资源管理器"> | <img src="docs/images/ai-assistant.png" width="420" alt="AI 助手窗口"> |

## Tech Stack

WPF (net10.0-windows10.0.19041, mixed with WinForms) · WebView2 · SQLite · Roslyn (in-app plugin compilation) · Velopack (auto-update)

## Quick Start

```powershell
# Prerequisite: .NET SDK 10.0
dotnet build SideDesk.slnx -c Debug
dotnet run --project src/SideDesk
```

## Repository Layout

```
├── SideDesk.slnx           Solution (4 source projects + 3 test projects)
├── src/SideDesk/           Main project: all source code and runtime resources
├── plugins/                Plugins (3 native DLL + 3 HTML)
├── tools/i18n/             Dictionary generation/validation scripts
├── docs/                   Domain docs (entry: docs/INDEX.md; English index: docs/en/INDEX.md)
├── AGENTS.md               AI coding guide (auto-read by Qoder/Claude Code and similar tools)
├── CLAUDE.md               Claude Code entry point (imports AGENTS.md)
└── .claude/ .qoder/        AI tool configuration and rules
```

## Developer Docs

| Topic | Document |
|---|---|
| Development loop / PR workflow | [docs/workflow.md](docs/en/workflow.md), [CONTRIBUTING.md](CONTRIBUTING.md) |
| Build & release | [docs/build.md](docs/en/build.md) |
| Internationalization (i18n) | [docs/i18n.md](docs/en/i18n.md) |
| Plugin system | [docs/plugins.md](docs/plugins.md) ([en](docs/en/plugins.md)), [docs/html-plugin-spec.md](docs/html-plugin-spec.md) |
| Architecture | [docs/architecture.md](docs/architecture.md) ([en](docs/en/architecture.md)) |
| Code conventions | [docs/conventions.md](docs/conventions.md) |
| File navigation | [docs/file-map.md](docs/file-map.md) |

## Module Sharing

Any set of elements can be shared with other people or teams: enter a share code to add them; shared controls are operable by every member (read-only mode available). One person can belong to multiple teams, and any desktop can mix shared modules from different teams (product-side details in [docs/product-and-developer-docs.md](docs/product-and-developer-docs.md) §4.3, Chinese).

## Release

Version numbers are generated from the build time by the csproj (`1.0.<days>.<HHmm>`). See [docs/build.md](docs/build.md) for the Velopack packaging command template (releases are cut from a separate release checkout). Notable changes are recorded by milestone in [CHANGELOG.md](CHANGELOG.md).
