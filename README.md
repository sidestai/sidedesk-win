# SideDesk（元桌微屏）

[![CI](https://github.com/gozhhu/sidedesk-win/actions/workflows/verify.yml/badge.svg)](https://github.com/gozhhu/sidedesk-win/actions/workflows/ci.yml)

中文 | [English](README.en.md)

Windows 桌面侧边栏工具：AppBar 常驻侧栏 + 便签/待办/数据看板/AI 助手/云盘（S3/WebDAV/百度）+ 插件系统。
产品介绍见 [docs/product-and-developer-docs.md](docs/product-and-developer-docs.md)（体验速览见其附录 A）。

## 技术栈

WPF（net10.0-windows10.0.19041，混用 WinForms）· WebView2 · SQLite · Roslyn（应用内插件编译）· Velopack（自动升级）

## 快速开始

```powershell
# 前置：.NET SDK 10.0
dotnet build SideDesk.slnx -c Debug
dotnet run --project src/SideDesk
```

## 目录结构

```
├── SideDesk.slnx           解决方案（4 源工程 + 3 测试工程）
├── src/SideDesk/           主工程全部源码与运行时资源
├── plugins/                插件（native DLL ×3 + HTML ×3）
├── tools/i18n/             多语言词典生成/校验脚本
├── docs/                   领域文档（入口：docs/INDEX.md；英文版：docs/en/INDEX.md）
├── AGENTS.md               AI 编码指南（Qoder/Claude Code 等工具自动读取）
├── CLAUDE.md               Claude Code 入口（导入 AGENTS.md）
└── .claude/ .qoder/        AI 工具配置与规则
```

## 开发文档

| 主题 | 文档 |
|---|---|
| 开发飞轮 / PR 流程 | [docs/workflow.md](docs/workflow.md)、[CONTRIBUTING.md](CONTRIBUTING.md) |
| 构建与发布 | [docs/build.md](docs/build.md) |
| 多语言（i18n） | [docs/i18n.md](docs/i18n.md) |
| 插件系统 | [docs/plugins.md](docs/plugins.md)、[docs/html-plugin-spec.md](docs/html-plugin-spec.md) |
| 架构 | [docs/architecture.md](docs/architecture.md) |
| 代码约定 | [docs/conventions.md](docs/conventions.md) |
| 文件导航 | [docs/file-map.md](docs/file-map.md) |

## 模块共享

支持选择若干元素共享给他人/团队：输入共享码即可添加，控件全员可操作（可设只读）；一人可属多团队，任意桌面可混合放置不同团队的共享模块（产品侧说明见 [docs/product-and-developer-docs.md](docs/product-and-developer-docs.md) §4.3）。

## 发布

版本号由 csproj 按构建时间自动生成（`1.0.<天数>.<HHmm>`），Velopack 打包命令模板见 [docs/build.md](docs/build.md)（发布在独立的发布检出目录进行）。重要变更按里程碑记入 [CHANGELOG.md](CHANGELOG.md)。
