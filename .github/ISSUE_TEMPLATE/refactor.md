---
name: 重构与结构改进
about: 外部行为不变的前提下改善结构（行为不变是硬要求）
labels: refactor
required: ["要解决的问题", "重构范围", "行为不变的证据", "AI 协作声明"]
---

<!-- frontmatter 的 required 是必需小节清单，也是 issue 模板校验的判据（判据只写一份，由
     tools/check-issue-template.ps1 读本文件）。删掉小节标题、只留占位符、空着不填，都会被
     issue-guard 打上 needs-template 标签并留言指出缺哪几节（见 docs/workflow.md）。 -->

## 要解决的问题

（当前结构哪里有代价：重复、耦合、难改、易陷坑；给实例，不要只说「代码不够好」）

## 重构范围

（改哪些文件/类；**明确写出不做的事**——范围外的另开 issue，不要顺手扩边）

## 行为不变的证据

（哪些测试 / 门禁 / 截图证明外部行为没变；重构方案必须能证明这一点，不能靠口头保证）

## AI 协作声明

（必填：产出这份 issue 的模型与 AI coding 工具；纯人工编写填「无」。见 `docs/conventions.md`「AI 协作声明」节）

- 模型：
- AI 工具：
