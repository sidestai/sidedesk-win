# issue 查重（向量相似度）

**它是什么**：新建或改动 issue 时，把它与本仓库所有 open issue 做向量相似度比对，给出"疑似重复 / 相关"的候选（[#583](https://github.com/gozhhu/sidedesk-win/issues/583)）。

**为什么需要**：`docs/workflow.md` 与 #576 都要求"发现问题先查重，重复则追加已有 issue"——但这一步此前**只有规范、没有工具**，实际靠人翻 open 列表和记忆。GitHub 自带搜索是词面匹配，同一现象换个说法就搜不到；而真正的重复常常正是"同因不同词"。代价是可见的：同一病根分列多个 issue，修复只落一处，另一条长期挂着，最后以"红着合并"或遗留态收场（#564、#565 即此类）。

引擎落在边车 `gateway/src/dedup/`，四种用法共用同一套判断——不共用就会出现"本地说是重复、CI 说不是"，那比没有工具更坏。

## 四种用法

| 用法 | 命令 / 机制 | 场景 |
|---|---|---|
| 命令行 | `node gateway/src/dedup/cli.ts check --title … --body …` | 建 issue 前手查；也可 `--number N` 查已有 issue |
| 全量扫描 | `node gateway/src/dedup/cli.ts scan` | 定期复核：把 open issue 里互相判重的聚成簇，人按簇处理 |
| MCP 工具 | `node gateway/src/mcp-server.ts`（stdio MCP 服务端） | 编码工具在开 issue 前自己调 `check_issue_duplicate` |
| issue 事件 | `.github/workflows/issue-dedup.yml` | issue 打开/编辑时自动查重，有相似项就地留提示评论 |
| PR 门禁 | `verify.yml` 的「查重门禁」步骤 | PR 声明关闭的 issue 与其它 open issue 判为重复时拦下 |

MCP 客户端配置（以 Claude Code 为例；`GH_TOKEN` 需 repo 读权限）：

```json
{
  "mcpServers": {
    "issue-dedup": {
      "command": "node",
      "args": ["<仓库路径>/gateway/src/mcp-server.ts"],
      "env": { "GITHUB_REPOSITORY": "gozhhu/sidedesk-win", "GH_TOKEN": "<token>" }
    }
  }
}
```

暴露两个工具：`check_issue_duplicate`（`title` / `body` / `number` / `repo`）与 `scan_open_issues`。

## 嵌入后端三档

| 档位 | 实现 | 代价 | 能力 |
|---|---|---|---|
| `local`（默认） | 内置零依赖编码器：字符 n-gram 特征哈希 + 次线性 TF | 零依赖、零网络、零 key | 判**词面重合**（含中文二元组） |
| `ollama` | 本机 ollama `POST /api/embed` | 需自备模型（默认 `bge-m3`） | 语义级 |
| `api` | OpenAI 兼容 `POST /embeddings` | 需 key（`SD_DEDUP_API_KEY`） | 语义级 |

**为什么默认不是真模型**：这条能力的入口要做到开箱可用，而本仓库的运行面是——边车零 npm 运行时依赖、Actions 存储额度 500MB、CI 里没有任何向量 API key。任何一个"默认档要下模型或要 key"的方案，都会让"建 issue 前先查重"落不了地。

**降级发生在整批之前**（`embed.ts` 的 `resolveEmbedder` 用一次最小探针确认可用性）：中途换后端 = 同一批向量分属两个空间，比对不报错、只给静默错误的相似度。降级原因随结果回带，不静默。

## 能力边界（实测，不是猜测）

同一批合成正负例在 `local` 档下的余弦（2026-10-10 实测）：

| 情形 | 相似度 |
|---|---|
| 整篇复述（近乎同文） | 0.99 |
| 标题微改、正文同文 | 0.90 |
| 标题同文、正文重写 | 0.81 |
| 标题同文、正文短且另写 | 0.58 |
| 同库不同 bug 但共享术语（噪声上限） | 0.43 |
| 真实语料里最高的一对（同话题，非重复） | 0.37 |
| 同话题不同问题 | 0.11 |
| **同一问题换种说法** | **0.04** |

最后一行是这张表里最要紧的一条：**`local` 对"换种说法"的同一问题几乎给零分——比无关对还低**。它抓的是"同一句话换个断句/换几个词"，抓不住"同因不同词"。这是词面编码器的能力边界，调阈值调不出来；要抓语义重复必须切 `ollama` / `api`。

阈值因此**按后端分档**（`gateway/src/dedup/check.ts` 的 `BACKEND_THRESHOLDS`，注释里带标定依据）。`local` 取 `duplicate 0.52 / related 0.44`：高于噪声上限 0.43，低于最弱正例 0.58，取值刻意偏保守——误报（让人去合并两条不同的问题、甚至拦住 PR）比漏报贵得多。语义档的默认值是经验值，**未经本机实测**（开发机无 ollama、无 key）：首次切过去请用 `scan` 复核分布后落进 `tuning.json` 覆盖。

## 文本组装（标题加权）

被嵌入的文本是 **标题 × 2 + 正文前 300 字**，不是"标题 + 全文"。这是实测出来的做法：

- 正文只出现一次标题时，一对真重复（标题同文、正文另写）全篇余弦只有 0.49——**与共享术语的噪声（0.43~0.53）完全不区分**，阈值落在哪里都是错的；
- 标题加权 + 正文截短后升到 0.58 以上，噪声仍在 0.43 以下，这才有阈值可用。

正文截短不是为了省 token，是为了不让它压过标题：正文长度随 issue 而变，让它主导等于让"写得啰嗦"稀释"讲的是什么"。**待查的新文本必须走同一套组装**（`composeIssueText`）——只给语料加权是典型的静默退化：分数照算，只是低到抓不住。

## 配置

取值优先级：**调用方显式参数 > 环境变量 > `tuning.json` > 内置默认**。

| 位置 | 放什么 | 为什么在这一层 |
|---|---|---|
| CLI 参数 | 这一次实验（阈值、后端、K） | 一次性，不进版本库 |
| 环境变量 | 随机器/随 CI 而变的：`SD_DEDUP_API_KEY`、`SD_DEDUP_API_URL`、`SD_DEDUP_API_MODEL`、`SD_DEDUP_OLLAMA_URL`、`SD_DEDUP_OLLAMA_MODEL`、`SD_DEDUP_BACKEND`、`SD_DEDUP_CACHE` | 凭据与端点不该进版本库 |
| `src/SideDesk/resources/tuning.json` 的 `dedup` 段 | 团队级标定：`backend` / `topK` / `maxBodyChars` | 参数外置（#78），改文件即生效 |
| 代码 `BACKEND_THRESHOLDS` | 各后端阈值默认值 | 量与后端绑定，放数据层会被"改一处影响所有后端" |

`apiKey` **刻意不进 `tuning.json`**：那份文件是随包资源、会进版本库。

仓库/凭据：`--repo`（或 `GITHUB_REPOSITORY`）、`GH_TOKEN` / `GITHUB_TOKEN`。语料走 GitHub REST（`fetchOpenIssues`），**不依赖 gh CLI**——门禁已经因为"节点没装 gh 就必红"吃过一次亏（#568）。

## 缓存

向量缓存在 `gateway/.cache/issue-dedup-embeddings.json`（已 gitignore；`SD_DEDUP_CACHE=none` 关闭），命中条件是**编号未变且 `updatedAt` 未变**——issue 一旦被编辑正文就变了，只看编号会让"改了标题的 issue"一直带着旧向量参与比对。

缓存**按嵌入后端指纹分键**（`Embedder.id` 含后端/端点/模型）：换后端即换向量空间，旧向量对新后端无效。指纹不匹配时整份作废，而不是逐条比对——静默跨空间比对给出的是"看起来正常"的错结论，这类错最难发现。

## 输出与措辞

- 报告把判据摆出来（后端、阈值、语料条数、相似度数值）：不给判据的高相似度无法被反驳，而无法被反驳的结论在工程上等于噪声。
- 措辞固定为"**这是提示不是判定**"，并给出建议动作（同一问题→补充到较早那条；只是共用术语→忽略）。
- `scan` 的簇报**最弱边**（簇内最低成对相似度）：它低说明这个簇是链式串起来的，可能混进了不同问题。
- 评论**幂等**（标记锚点 + 就地改写，内容不变则不发写请求）；**无相似项时不新发评论**——每个新 issue 底下挂一条"没发现重复"是纯噪声，但此前发过的那条要改写掉，否则留着过期结论。

## PR 门禁的取舍：fail-open

门禁只在**真发现重复**时失败（exit 1）；语料或后端不可用、`gh` 读 PR 失败等基础设施问题一律**放行并打印原因**。理由是本仓库的既有教训（#568、#501）：一条依赖外网的门禁把 CI 整片弄红，代价是所有人停摆，而它挡住的只是"少一次重复提醒"。跳过绝不静默。

## 不做什么

- **不自动关闭/合并 issue**：相似≠同一件事，这条判断归人。
- **不判"该不该开这个 issue"**：它只回答"有没有很像的已有 issue"。
- **MCP 工具不写 issue**：只读语料、回结论，写操作留在人的手里。

## 相关

- 引擎：`gateway/src/dedup/`（`embed` / `similarity` / `corpus` / `check` / `report` / `notify` / `cli`）
- MCP 服务端：`gateway/src/mcp-server.ts`；HTTP 端点：`POST /dedup/check`
- 流程规范：`docs/workflow.md`（issue→分支→CI→合并）、`docs/conventions.md`（AI 协作声明）
- 相邻机制：`tools/check-pr.ps1`（PR 联动审计）、`tools/close-issues-on-dev-merge.ps1`（关闭关键字，与查重门禁取同一份文本）
