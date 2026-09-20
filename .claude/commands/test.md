---
description: 跑单测 + CI 同款四道门禁
---

依次执行并汇总（任何一步失败即报出，不再继续）：

```
dotnet test SideDesk.slnx -c Debug
dotnet build SideDesk.slnx -c Release
dotnet build src/SideDesk/SideDesk.csproj -c Debug -p:ApiRegion=en
powershell -ExecutionPolicy Bypass -File tools/i18n/check-i18n.ps1
```

四步全绿 = 与 `.github/workflows/ci.yml` 等价的本地门禁。流程说明见 docs/workflow.md。
