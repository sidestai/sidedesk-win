# E2E 测试服务（E2eTestService）

> **这是仓库唯一被允许的 E2E 执行入口**（AGENTS.md 红线 12 / #744）：所有 E2E 必须经本服务跑，
> 禁止在开发机桌面直跑（会拉起真实 SideDesk.exe 污染桌面）。

把 E2E 档（`tests/SideDesk.IntegrationTests` 集成档 + `tests/SideDesk.Tests` 的 `*E2ETests`）封装成一个**环回 HTTP 服务**，部署到
docker Windows 阶梯③节点（`windows-ci`，dockur/windows）后，由宿主 / CI 远程触发并把
结构化结果与取证取回（issue #739）。

## 为什么存在

集成档有 6 条 `RequiresWindows` 用例（AppBar 全屏让位 / LL 钩子修饰键 / 便签预览），
Wine 近似不了（#635 的三级阶梯把它们判给阶梯③）。但阶梯③此前**零触发入口、零取证出口**——
本服务补上这两端：一条 HTTP 就能在真 Windows 上跑套件，结果以 JSON + TRX + 原始日志落盘。

## 端点

| 方法 | 路径 | 说明 |
|---|---|---|
| GET | `/health` | 服务与仓库就绪状态（dotnet 版本、仓库根、配置） |
| POST | `/run` | 入队并**同步等到终态**，返回作业快照；body 可省 |
| GET | `/jobs` | 全部作业（入队升序） |
| GET | `/jobs/{id}` | 单个作业快照 |
| POST | `/jobs/{id}/cancel` | 请求取消（kill 进程树） |

`POST /run` body（JSON，字段皆可选）：

```json
{ "suite": "RequiresWindows", "filter": "", "noBuild": false, "configuration": "Debug", "ci": true, "target": "integration" }
```

`suite` 取值：`All`（默认，含 RequiresWindows）、`Service`、`Desktop`、`RequiresWindows`。
`filter` 追加 `&` 连接的 vstest 过滤片段。

`target` 取值（**白名单，不接受任意路径**——服务能以 `dotnet test` 身份执行任意项目）：

| target | 程序集 | 圈定过滤 |
|---|---|---|
| `integration`（默认） | `tests/SideDesk.IntegrationTests` | `Category=Integration` |
| `e2e-named` | `tests/SideDesk.Tests` | `FullyQualifiedName~E2ETests` |

`e2e-named` 覆盖 `SideDesk.Tests` 里 E2E 命名的真进程用例（`ModuleApiBusE2ETests` /
`DeskPetPluginE2ETests` / `TavernAiPluginE2ETests`）——「所有 E2E 经服务」要名副其实就得带上它们，
否则只覆盖了集成程序集。`ci`（默认 `true`）在子进程设
`CI=true`——少数用例自带 CI 守卫（全屏让位②③依赖 Shell 的 `ABN_FULLSCREENAPP` 通知，该通知由
「前台激活」触发，无头 VM 会话 `GetForegroundWindow()==0` 永不触发）；设 `ci:false` 可在有人
值守的交互桌面强制跑它们。

示例：

```bash
curl http://127.0.0.1:19295/health
curl -X POST http://127.0.0.1:19295/run -H 'Content-Type: application/json' \
     -d '{"suite":"RequiresWindows"}' | jq .
curl http://127.0.0.1:19295/jobs | jq '.[].status'
```

## 运行

```powershell
# 本机（Windows）直接跑
dotnet run -p tools/e2e-service -c Debug -- --port 19295 --repo <仓库根> --dotnet dotnet.exe

# guest 侧供给（装 SDK/发布/注册计划任务）见 tools/provision-e2e-service.ps1
# 宿主侧触发（开隧道 + POST /run）见 tools/invoke-e2e-service.ps1
```

参数：`--port`（默认 19295）、`--repo`（默认从当前目录向上找 `SideDesk.slnx`）、
`--work-dir`（默认 `<repo>/artifacts/e2e-service`）、`--dotnet`（默认 `dotnet`）、
`--configuration`（默认 `Debug`）、`--self-test`（跑 TRX/汇总解析器阳性对照，不启动服务）。

```bash
dotnet run --project tools/e2e-service -c Release -- --self-test   # 16/16 passed
```

`--self-test` 用内嵌夹具覆盖：TRX 计数/失败明细、全绿 TRX、中英两种 locale 的控制台汇总兜底、
缺文件不抛。**这不是装饰**——它上线第一天就抓到过汇总兜底「只看标签首次出现、被前缀
『失败!』挡住」的真 bug（见 `E2eTrxParser.Extract` 注释）。

## 已知边界（如实写清）

- **作业历史在服务重启后清空**：`GET /jobs` 来自进程内内存表，服务重启（含 provision 重发布）
  后只看到新作业。**产物不会丢**——每个作业的 `results.trx` / `stdout.log` / `build.stdout.log`
  仍在其 `--work-dir` 子目录里（job 快照里的路径在重启前取到可直接用）。需要跨重启的作业清单
  目前靠文件系统，未做持久化索引。
- **不鉴权**：只绑回环，与产品 19191/19192/19195 同口径（本机调试面）。若能以 `dotnet test` 身份
  执行任意过滤的面暴露到网络即为提权，故绑定面绝不可放宽。

## 设计要点

- **先构建解决方案、再测试**：默认先 `dotnet build SideDesk.slnx` 再 `dotnet test --no-build`
  （`noBuild:true` 跳过构建）。这不是优化而是正确性要求——集成档断言
  `modules/PomodoroSidecar/*.exe` 与 `resources/ui/cards/*.yaml` 随包存在，而这些产物来自
  独立项目（OutputPath 直接落主工程 bin），只构建测试项目带不出它们（与 `verify.yml` 集成档同口径）。
  构建失败即判红、不再跑测试。
- **串行单车道**：同一时刻只跑一个套件。桌面独占用例（`Resource=Desktop`）全机独占，
  并发即互踩（与 TestKit `E2eScheduler` / #707 同语义）。
- **TRX 为主判据、控制台汇总为兜底**：汇总行随 locale 变（中文「失败:」/英文「Failed:」），
  按它写死解析会在换语言时静默失准；TRX 结构化且语言无关。TRX 缺失（构建失败）时回退，
  但不会因此判绿。
- **取消 kill 进程树**：`dotnet → vstest → testhost → 被测 SideDesk` 一并回收，防残留。
- **只绑回环**：本服务能以 `dotnet test` 身份执行任意过滤，绝不能暴露到网络面。
- **`CI=true` 默认**：把「已知环境边界」与「产品回归」分开——前者按用例自身声明的守卫显式跳过
  （skipped 计数可见），后者才判红。
- **不参与主构建**：独立工具工程，不进 `SideDesk.slnx`（先例 `tools/ui-render-harness`），
  CI 构建解决方案时不带它。
