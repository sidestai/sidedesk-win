---
name: 文档与规范缺口
about: 文档过时 / 对象未登记 / 规则缺 CI 检查——飞轮缺口用这个
labels: documentation
required: ["缺口在哪", "影响", "修正方案", "AI 协作声明"]
---

<!-- frontmatter 的 required 是必需小节清单，也是 issue 模板校验的判据（判据只写一份，由
     tools/check-issue-template.ps1 读本文件）。删掉小节标题、只留占位符、空着不填，都会被
     issue-guard 打上 needs-template 标签并留言指出缺哪几节（见 docs/workflow.md）。 -->

## 缺口在哪

（哪个文档 / 门禁 / 注册表与实际不符；给可核对的坐标：文件路径 + 节或行）

## 影响

（谁会踩到、代价是什么；尤其说清「为什么现在没人发现」——这决定了要补哪一类机制）

## 修正方案

（改文档？加门禁？补登记？——修机制不补症状，见 `docs/conventions.md` 修复纪律节）

## AI 协作声明

（必填：产出这份 issue 的模型与 AI coding 工具；纯人工编写填「无」。见 `docs/conventions.md`「AI 协作声明」节）

- 模型：
- AI 工具：
