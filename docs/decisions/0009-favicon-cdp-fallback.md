# 0009. favicon 抓取降级链：直连 → CDP 浏览器兜底

日期：2026-09-21 ｜ 关联 issue：#49（#42 的机制补完）

## 背景

常用网址的图标依赖 `FaviconService` 抓取。issue #42 修掉了「坏内容入库 / 小图放大模糊 / 多帧取错」三类问题后，实机复检仍无图标：

- `chat.deepseek.com` 对 .NET `HttpClient` 直连返回 **202 空体**（代理下）/ **403 CloudFront 拦截页**（直连下）——页面取不到，图标链接无从解析；
- 用真实浏览器（curl + 浏览器 UA 对比验证）则返回 **200 真页面**，其声明为：
  ```html
  <link rel="apple-touch-icon" sizes="180x180" href="https://fe-static.deepseek.com/chat/icon-180.png">
  <link rel="icon" type="image/x-icon" href="https://fe-static.deepseek.com/chat/favicon.svg">
  ```
  即 `rel=icon` 指向 **SVG**（且被站点错标成 `type=image/x-icon`），而可用栅格图标是 `apple-touch-icon` 的 180×180 PNG（既有解析器按 sizes 面积优先，正好选中它）；
- 该 CDN 图标本身 **可直连取回**（200 / 7384 字节 / PNG 魔数）——所以缺的只是「拿到真页面」这一步。

结论：**反爬拦的是 .NET 客户端的指纹，不是浏览器**；图标抓取需要一个真实浏览器上下文的兜底通道。

## 决策

`FaviconService.FetchFaviconAsync` 采用**降级链**：**直连（快路径）→ CDP 浏览器（反爬兜底）**。

新增 `Services/CdpPageFetcher.cs`（internal static）：复用既有 `CdpBrowserService` 的 CDP 连接，在浏览器里**后台标签页导航**到目标 URL，再以 `Network.getResponseBody` 取原始字节——HTML 与图片二进制统一处理，不引入 `fetch()`（跨域被 CORS 拦）也不引入新依赖。

- **触发时机**：直连页面抓取失败/空体/解析不到图标声明；或候选项直连内容被判非图片（`GuessExt` → null）。
- **不可用即快速失败**：无浏览器连接 / 超时（默认 8s）→ 返回 null，保持既有「空占位、按节流重试」语义，绝不拖慢快路径，也不自启动浏览器（沿用「CDP 自启动已禁用」的既有决策）。
- **闸门在设置**：端口取 `Settings.CdpDebugPort`（隐藏浏览器与用户浏览器同一口径）；测试用 `PortOverride` 接缝（同 ADR-0003 思路）。

## 实现取证（踩过的坑，勿重蹈）

CDP 事件流实测（`tests/SideDesk.Tests/CdpPageFetcherTests.cs` 的 Trace 落盘 + 桩服务请求流水）：

| 事实 | 后果 |
|---|---|
| `ResourceTypeType.ToString()` 是 record 转储（`"ResourceTypeType { Value = Document }"`），真值在 `.Value` | 按 `ToString()=="Document"` 判文档**永不命中** |
| **子资源请求也携带 loaderId**（同一 loaderId 下有 `type=Other` 的请求） | 只按 loaderId 判文档会**误领子资源**（实测抓到 `/icon.png` 当文档） |
| 新导航会 **abort** 上一个文档 → `Network.loadingFailed` | 挑战页自刷新时首个文档必然报失败，须等过结算窗口再判，否则误报失败 |
| 事件到达顺序 ≠ 导航先后 | 只取「最后认领的文档」会取错（实测取回门页）→ 须按帧树 **live LoaderId** 反查「当前显示的文档」 |
| WAF 挑战页靠 JS 解出 token 后 `location.reload(true)` | 只取第一个文档拿到的是**挑战壳**，必须等页面自刷新落定（结算窗口 1.2s） |

## 实机验收（2026-09-21，真机 + headless Edge 153，端口 9222）

冷 profile 首抓（隐藏浏览器无 UA 覆盖）→ 边缘 403 拦截页（919 字节），空占位；
**同 profile 第二次抓取即整链成功**：

```
[Favicon] page https://chat.deepseek.com len=0                      ← .NET 直连：202 空体
[CDP] WebSocket connected: ws://127.0.0.1:9222/...                  ← 应用复用既有 CDP 连接
[Favicon] cdp ok https://chat.deepseek.com len=10072                ← 浏览器取回真页面
[Favicon] page ... via cdp len=9824 parsed=https://fe-static.deepseek.com/chat/icon-180.png
[Favicon] cand https://fe-static.deepseek.com/chat/icon-180.png len=7384 ext=.png
[Favicon] heal https://chat.deepseek.com -> ...favicons\https___chat_deepseek_com.png
```

落盘文件经校验为 **180×180 真 PNG（7384 字节）**。两条实证推论：

- **冷 profile 首访只能拿到 WAF 挑战页**（挑战在标签页里继续解、token 落进 profile）→ 预热后重试成功；
  用户真实浏览器 profile 天然是热的 → 首次即成功。节流重试（10 分钟 TTL）正好覆盖这条预热路径。
- 隐藏浏览器**不覆盖 UA** 时带 `HeadlessChrome` 标记，部分站点（CloudFront 边缘）直接 403，
  连挑战页都不给；换成普通 Chrome UA 即进入挑战流程（同一 profile 实测对比）。

## 影响

- 反爬站点（AWS WAF / CloudFront / TLS 指纹类）的图标可在**用户的真实浏览器上下文**取回：用户浏览器已过闸（有 token cookie），隐藏浏览器亦可自解 JS 挑战。
- 新增对「浏览器可用」的软依赖：无浏览器时行为与从前一致（空占位）。
- **不支持仅声明 SVG 图标的站点**（WPF 无法直接渲染 SVG）——本 ADR 范围内的站点（如 deepseek）因同时声明了栅格 apple-touch-icon 而不受影响；仅 SVG 的站点留作后续 issue。
- 每次兜底会用一次后台标签页导航（复用既有标签页、不新建窗口；无页面时才开后台页并在结束时关闭）。

## 备选方案与否决理由

| 方案 | 否决理由 |
|---|---|
| 只用 .NET 直连（含更精细的 UA/头部伪装） | 站点拦的是 TLS/JA3 指纹，改头部无效（实测 curl 200 / .NET 403） |
| 引入 headless 自启动 | 与既有「CDP 自启动已禁用（2026-06-09）」决策冲突；且安装体积/启动成本高 |
| 页面内 `fetch()` 取字节 | 目标站点无 CORS 头，跨域被浏览器拦（同源策略），且取不到二进制 |
| 引入 SVG 渲染库（SharpVectors 等） | 体积与维护成本大于收益；仅在后续「仅 SVG 站点」需求成立时再评估 |
