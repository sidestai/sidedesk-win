---
description: 多语言词典/代码一致性校验（提交前必跑）
---

```
powershell -ExecutionPolicy Bypass -File tools/i18n/check-i18n.ps1
```

- 输出摘要 + `tools/i18n/check-report.md`
- 判定：不新增 ERROR；警告与上次基线持平即可
- 若校验失败，按 docs/i18n.md 的新增键流程修（keymap → gen-dicts → 复检）
