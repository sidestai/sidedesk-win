# ADR-0001：src/ 布局与 AI Coding 脚手架

- 日期：2026-09-19
- 状态：已实施（分支 `restructure/ai-coding-layout`）

## 背景

主工程 79 个源文件平铺仓库根目录；无 AGENTS.md/CLAUDE.md/.claude/.qoder，AI 工具（Claude Code CLI、Qoder IDE）每次会话都要重新摸索项目结构。文档零散（README 是发布笔记）。

## 决策

1. 主工程整体迁入 `src/SideDesk/`（csproj + 全部源码 + 运行时资源），仓库根只留文档/配置/插件/工具。
2. 建立 AI Coding 标准脚手架：
   - `AGENTS.md`（Qoder 原生识别，跨工具标准）+ `CLAUDE.md`（`@AGENTS.md` 导入，单一事实源）
   - `.claude/`（settings + commands）、`.qoder/rules/`（按激活类型渐进加载）
   - `docs/` 按"单文件单主题"重组，入口文档只放文档地图，AI 按需读取（渐进式加载、高内聚低耦合）
3. `.qoder` 从 .gitignore 移除，规则随仓库共享。

## 关键不变量（重构时必须保持）

- csproj 是**纯 glob** 引用：整树移动后 pack URI / 相对 Source / Content 路径全部不变——**不要**把 csproj 和源码分离移动
- 运行时路径全部基于 `AppContext.BaseDirectory`，与源码树布局无关
- `PluginBuildService` 用 Roslyn 内存编译，不引用 csproj；插件工程改路径只影响 3 个插件 csproj + slnx
- i18n 脚本以 `$PSScriptRoot\..\..` 定位仓库根，源码目录前缀硬编码在脚本变量里

## 后果

- 根目录从 80 文件降到 7 项；AI 上下文入口（AGENTS.md ~60 行）远小于旧布局的全目录扫描
- 构建产物路径变化：SystemCleaner 输出到 `src/SideDesk/bin/.../plugins/`（csproj 已同步）
- `tools/i18n/gen-keymap.ps1` 扫描排除正则需含 `src\SideDesk\(obj|bin|langs)`，否则会把构建产物扫进键表
