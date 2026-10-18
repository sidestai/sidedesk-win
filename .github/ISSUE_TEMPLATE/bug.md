---
name: 缺陷报告
about: 报告一个需要修复的问题
labels: bug
required: ["要解决的问题", "复现步骤", "期望行为", "实际行为", "环境", "AI 协作声明"]
---

<!-- frontmatter 的 required 是必需小节清单，也是 issue 模板校验的判据（判据只写一份，由
     tools/check-issue-template.ps1 读本文件）。删掉小节标题、只留占位符、空着不填，都会被
     issue-guard 打上 needs-template 标签并留言指出缺哪几节（见 docs/workflow.md）。 -->

## 要解决的问题

（一句话说清：什么场景下出了什么错、对用户/协作者的影响）

## 复现步骤

1.
2.

## 期望行为

## 实际行为（含日志/截图）

日志位置：`%LocalAppData%\SideDesk\Logs\`（app.log / http.log / crash.log）

## 环境

- 版本（设置-关于 / app.log 首行）：
- 系统：

## AI 协作声明

（必填：产出这份 issue 的模型与 AI coding 工具；纯人工编写填「无」。见 `docs/conventions.md`「AI 协作声明」节）

- 模型：
- AI 工具：
