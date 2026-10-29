# ADR-0023：http.* 能力的安全面——受限出站族设计

- 日期：2026-09-30
- 状态：**已定，v1 随本批落地**（issue #162 消费端扩展；承接 ADR-0019 能力注册表、#169 API Bus v1、#171 授权层）
- 关联：issue #162；ADR-0018 §4（复用单元是能力）、ADR-0019（§2 三时刻、§6 分层）
- 无取代关系

## 背景

API Bus v1（#169）实现了 log/test/store 三族，`http.fetch` **显式返回 -32000 未实现**——因为 http 族是
唯一给模块开**网络出站**的能力，安全面必须先定形再开门（本 ADR 就是那个"先定"）。

### 威胁模型（模块是不可信边界的第三方法码）

| 威胁 | 形态 | 本设计的对策 |
|---|---|---|
| SSRF 打内网 | 模块让宿主 fetch `http://192.168.x.x/管理页`、`127.0.0.1` 上的本机服务 | **解析后 IP 黑名单**（见 §1）：环回/私网/链路本地一律拒 |
| 云元数据窃取 | `169.254.169.254`（云实例元数据，含凭据） | 链路本地段在黑名单内 |
| 数据外传 | 模块把本地读到的数据 POST 到任意外网 | **授权闸 + 审计**：http.* 族必须显式授予（官方模块**不种子**），每次调用记 URL/状态；v2 加目标白名单（未决） |
| 资源耗尽 | 巨大响应/慢端点拖垮宿主 | 硬上限：响应 2 MiB、请求体 64 KiB、总超时 10s（§2） |
| 重定向绕过 | 首跳公网 → 302 跳内网 | v1 **禁自动重定向**（§3） |
| DNS rebinding | 校验时解析公网 IP、连接时再解析回内网 | **v1 未完全解决**（诚实标注，见「未决」）；缓解：禁重定向 + 黑名单同时校验字面 IP |

## 决策

### 1. 出站黑名单（deny-by-default 的 IP 层）

解析 URL 主机名的**全部** IP 地址，任一命中黑名单即拒（`http.denied` 业务错误，码 2003）：

- 环回：`127.0.0.0/8`、`::1`；字面 IP 与 `localhost` 主机名同判
- 私网：`10.0.0.0/8`、`172.16.0.0/12`、`192.168.0.0/16`、`fc00::/7`
- 链路本地（含云元数据）：`169.254.0.0/16`、`fe80::/10`

非 http/https scheme、非绝对 URL、解析失败 → 同码拒绝。**v1 无豁免开关**（内网场景真实出现时
再讨论 tuning 级开关，且应是**授权 UI 里的逐模块例外**，不是全局后门）。

### 2. 硬上限（对齐既有习惯：防病态输入是宿主职责）

| 项 | 上限 | 超限行为 |
|---|---|---|
| 总超时（连接+读） | 10 s | `http.timeout`（2004） |
| 响应体 | 2 MiB | `http.too_large`（2005） |
| 请求体 | 64 KiB | `http.request_too_large`（2006） |
| 传输层失败（DNS 外的连接错误） | — | `http.error`（2008） |

### 3. 方法与重定向

- 仅 **GET / POST**（其余 → `http.method` 2007）
- **请求头走逐头白名单**（#850，2026-10-29）：`http.fetch` 接受可选 `headers`（string→string 对象），
  只放行 `authorization` / `content-type` / `accept` 三者，其余 → `http.denied`（2003，消息带
  `header_not_allowed`）。上限：最多 8 个头、单值 ≤ 4 KiB、头名 ≤ 64 字符；**值含 CR/LF 直接拒**（头注入面）。
  未给 `content-type` 且带 body 时仍固定 `text/plain; charset=utf-8`；无 body 时内容头被忽略。
  白名单按「允许什么」收口而非黑名单——加一个头要同时改本节与 `ModuleApiBus.HeaderAllowList`
- **禁自动重定向**：3xx 把 status 原样返回给模块，由它自己决定（跳转目标仍受同一黑名单约束——因为
  模块得再发一次 fetch，校验在那一跳发生）

### 4. 处理模型：随帧泵串行

宿主能力调用与 NDJSON 帧泵**串行**（一帧处理完再读下一帧）——10s 上限即一次慢调用对后续帧的最大延迟。
**代价如实**：声明了 http.* 的模块若同时依赖及时事件流，慢 fetch 会挤占它自己的事件（自己阻塞自己，
不跨模块）。跨模块互不影响（一模块一 Sidecar 一进程一泵）。异步并行化留未决。

### 5. 授权与审计（复用既有三层）

- **声明**：模块握手 capabilities 含 `http.*`（ADR-0019 §4）
- **授权**：`ModuleAuthorizationStore` 授予 http 族——**官方模块种子不含它**（pomodoro 只种子 timer/config）；
  未授予 → 2002 `capability_not_granted`（#171 既有路径）
- **审计**：每次调用 `RuntimeLog.Info("[api-bus] http {module} {method} {url} → {status} {bytes}")`——
  URL 全量入日志（含查询串；查询串可能带凭据，v1 取审计可见性优先，标注在案）。
  **请求头只记名、不记值**（#850）：成功行追加 `hdr=[authorization,content-type]`，`Authorization` 的
  值绝不入日志；头被拒时日志同样只出现头名

### 6. 线上形状（ADR-0020 教训：不序列化 C# record）

```json
// 请求：http.fetch { "url": "https://...", "method": "GET", "body": "…", "headers": { "Authorization": "Bearer …" } }
//       method / body / headers 均可省；headers 只接受 authorization / content-type / accept
// 成功：{ "status": 200, "contentType": "text/plain", "body": "…" }
// 失败：error { "code": 2003..2008, "message": "http.denied: …" }   // 2008 = http.error 传输失败
```

body **仅 UTF-8 文本**（二进制/base64 未决）。

## 后果

**利好**：http 族从"占位未实现"变为**可用且带护栏**；SSRF/耗尽/注入三类已知攻击面在 v1 即关闭。

**代价与边界**
1. DNS rebinding TOCTOU 未完全解决（校验与连接两次解析之间可变）——彻底解是"钉住解析 IP 连接"，
   会破坏 TLS SNI/虚拟主机，v1 不做；
2. 内网自建服务（如本机 Ollama）v1 **不可达**——这是 deny-by-default 的有意代价；
3. 串行处理模型下慢 fetch 挤占同模块事件流（§4）；
4. URL 全量审计可能把查询串里的凭据写进日志（§5）。

## 未决 / 延后

- **DNS rebinding 钉 IP**：需要连接层配合（SNI 分离），出现真实攻击面再做
- **逐模块目标白名单**（授权 UI 的第三维度：不只授"能不能 http"，还授"能到哪些域"）→ 随 #163 授权 UI
- 二进制 body（base64）、流式、并行处理 → 真实需求出现再开

## 变更记录

| 日期 | 变更 | 关联 |
|---|---|---|
| 2026-10-29 | §3 收口「请求头白名单」未决项：`headers` 参数 + authorization/content-type/accept 逐头白名单 + 注入面与长度上限；§5 审计只记头名；§6 线上形状补 `headers` | #850 |
