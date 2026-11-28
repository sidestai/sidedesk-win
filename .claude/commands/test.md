---
description: 跑单测 + CI 同款十六道门禁
---

依次执行并汇总（任何一步失败即报出，不再继续）：

```
dotnet test SideDesk.slnx -c Debug --filter "Category!=Integration"
dotnet build SideDesk.slnx -c Release
dotnet build src/SideDesk/SideDesk.csproj -c Debug -p:ApiRegion=en
powershell -ExecutionPolicy Bypass -File tools/i18n/check-i18n.ps1
powershell -ExecutionPolicy Bypass -File tools/check-registry.ps1
powershell -ExecutionPolicy Bypass -File tools/check-style.ps1
powershell -ExecutionPolicy Bypass -File tools/check-wiring.ps1
powershell -ExecutionPolicy Bypass -File tools/check-ui-decoupling.ps1
powershell -ExecutionPolicy Bypass -File tools/check-theme-coupling.ps1
powershell -ExecutionPolicy Bypass -File tools/check-ui-yaml.ps1
powershell -ExecutionPolicy Bypass -File tools/check-module-manifest.ps1
powershell -ExecutionPolicy Bypass -File tools/check-silent-catch.ps1
powershell -ExecutionPolicy Bypass -File tools/check-cost.ps1
powershell -ExecutionPolicy Bypass -File tools/check-rules.ps1
powershell -ExecutionPolicy Bypass -File tools/check-naming.ps1
powershell -ExecutionPolicy Bypass -File tools/check-complexity.ps1
powershell -ExecutionPolicy Bypass -File tools/check-domain-direction.ps1
powershell -ExecutionPolicy Bypass -File tools/check-antipattern.ps1
powershell -ExecutionPolicy Bypass -File tools/check-ps1-encoding.ps1
powershell -ExecutionPolicy Bypass -File tools/check-selftest.ps1
```

全绿 = 与验证工作流（`.github/workflows/verify.yml`）等价的本地门禁。流程说明见 docs/workflow.md。

测试跑完后回收残留进程（可选但建议——dotnet test 后 MSBuild 节点复用进程会常驻）：

```
powershell -ExecutionPolicy Bypass -File tools/tests/cleanup-test-processes.ps1
```

说明：TestKit 拉起的进程已由 kill-on-close 作业在内核层兜底回收（ProcessReaper，见 docs/workflow.md 测试环），此脚本是双保险。
