import { readFileSync } from "node:fs";
import { pathToFileURL } from "node:url";
import { loadConfig, checkAgainstOpen, scanOpen, type ConfigOverrides, type DedupDeps } from "./check.ts";
import { renderClusters, renderComment, renderMatches } from "./report.ts";
import { findMarkedComment, upsertIssueComment } from "./notify.ts";

/**
 * 查重命令行（#583）：本地手查 / Action 自动评论 / CI 门禁三种用法共用这一个入口。
 *
 * 为什么是"一个入口三个子命令"而不是三个脚本：三者要的判断完全一致（同一引擎、同一阈值、
 * 同一后端选择），拆成三份实现必然漂移——而漂移的表现是"本地说是重复、CI 说不是"，
 * 这类不一致比没有工具更坏。差异只在**取数来源**和**出口**。
 *
 * 退出码：0 = 通过/无发现；1 = 门禁拦下（有重复）；2 = 用法或环境错误。
 */

const USAGE = `用法：node gateway/src/dedup/cli.ts <子命令> [选项]

子命令：
  check                 查一段文本（或一条已有 issue）与全部 open issue 的相似度
  scan                  扫描全部 open issue，输出互相判为重复的簇
  comment --number N    查重并把结果写入该 issue 的评论（幂等改写，不刷屏）
  gate                  门禁：给定 issue 之间若判为重复即失败（exit 1）

通用选项：
  --repo <owner/name>       仓库（默认取 GITHUB_REPOSITORY）
  --backend <local|ollama|api>  嵌入后端（默认 local，见 docs/issue-dedup.md）
  --api-key <key>           云端嵌入 key（亦可 SD_DEDUP_API_KEY）
  --api-url/--api-model     云端端点与模型
  --ollama-url/--ollama-model   本机 ollama 端点与模型
  --top-k <n>               最多返回几条相似项
  --duplicate-threshold <f> 判"重复"的相似度阈值
  --related-threshold <f>   判"相关"的相似度阈值
  --cache <path|none>       向量缓存位置（默认 gateway/.cache/）
  --json                    以 JSON 输出

check 专属：
  --title <文本>            待查标题
  --body <文本>             待查正文
  --body-file <路径>        待查正文从文件读（避免 shell 转义改形）
  --number <N>              查已有 issue（正文以仓库为准）

comment 专属：
  --number <N>              目标 issue
  --dry-run                 只打印评论内容，不写

gate 专属：
  --issues <N,N,...>        直接给出待查 issue 编号
  --text-file <路径>        从文件（PR 正文+commit 摘要）里抽 fixes/closes/resolves #N
`;

export interface ParsedArgs {
  command: string;
  flags: Map<string, string>;
  positional: string[];
}

/** 极简参数解析：`--key value` 与布尔 `--key`（值记 "true"）。无第三方依赖是边车的既定约束。 */
export function parseArgs(argv: readonly string[]): ParsedArgs {
  const flags = new Map<string, string>();
  const positional: string[] = [];
  let command = "";
  for (let i = 0; i < argv.length; i++) {
    const a = argv[i]!;
    if (a.startsWith("--")) {
      const eq = a.indexOf("=");
      if (eq > 0) {
        flags.set(a.slice(2, eq), a.slice(eq + 1));
        continue;
      }
      const key = a.slice(2);
      const next = argv[i + 1];
      if (next !== undefined && !next.startsWith("--")) {
        flags.set(key, next);
        i++;
      } else {
        flags.set(key, "true");
      }
      continue;
    }
    if (command.length === 0) command = a;
    else positional.push(a);
  }
  return { command, flags, positional };
}

/**
 * 抽取关闭关键字命中的 issue 编号。
 * **与 tools/close-issues-on-dev-merge.ps1 的 `$CloseKeywordPattern` 是同一份语义**——
 * 两处判据不同会让"门禁说这个 PR 关联了谁"与"实际会关谁"不一致，改动须同步（该脚本有 SelfTest 守它）。
 */
export function closeTargets(text: string): number[] {
  const out = new Set<number>();
  for (const m of text.matchAll(/(?:fixes|closes|resolves)\s+#(\d+)/gi)) {
    const n = Number(m[1]);
    if (Number.isInteger(n) && n > 0) out.add(n);
  }
  return [...out].sort((a, b) => a - b);
}

function num(flags: Map<string, string>, key: string): number | undefined {
  const raw = flags.get(key);
  if (raw === undefined) return undefined;
  const v = Number(raw);
  return Number.isFinite(v) ? v : undefined;
}

function resolveRepo(flags: Map<string, string>, env: NodeJS.ProcessEnv): string {
  return flags.get("repo") ?? env["GITHUB_REPOSITORY"] ?? "";
}

function resolveToken(env: NodeJS.ProcessEnv): string {
  return env["GH_TOKEN"] ?? env["GITHUB_TOKEN"] ?? "";
}

function configOverrides(flags: Map<string, string>): ConfigOverrides {
  const backend = flags.get("backend");
  return {
    backend: backend === "local" || backend === "ollama" || backend === "api" ? backend : undefined,
    topK: num(flags, "top-k"),
    duplicateThreshold: num(flags, "duplicate-threshold"),
    relatedThreshold: num(flags, "related-threshold"),
    cachePath: flags.get("cache") === "none" ? "" : flags.get("cache"),
    apiKey: flags.get("api-key"),
    apiBaseUrl: flags.get("api-url"),
    apiModel: flags.get("api-model"),
    ollamaBaseUrl: flags.get("ollama-url"),
    ollamaModel: flags.get("ollama-model"),
  };
}

export interface CliIo {
  out: (line: string) => void;
  err: (line: string) => void;
  fetchImpl?: typeof fetch;
}

/** 入口：返回退出码（不直接 process.exit，便于单测断言）。 */
export async function main(argv: readonly string[], env: NodeJS.ProcessEnv = process.env, io: CliIo = defaultIo()): Promise<number> {
  const { command, flags } = parseArgs(argv);
  if (command === "" || command === "help" || flags.has("help")) {
    io.out(USAGE);
    return command === "" ? 2 : 0;
  }
  const repo = resolveRepo(flags, env);
  const token = resolveToken(env);
  const cfg = loadConfig(configOverrides(flags), env);
  const deps: DedupDeps = { repo, token, fetchImpl: io.fetchImpl };
  const json = flags.has("json");

  // 四个子命令都要读 GitHub 语料：缺 token/repo 一律用法错误，而不是"看起来通过了"
  if (repo.length === 0 || token.length === 0) {
    io.err("需要 --repo <owner/name>（或 GITHUB_REPOSITORY）与 GH_TOKEN/GITHUB_TOKEN——查重语料来自 GitHub API。");
    return 2;
  }

  switch (command) {
    case "check":
      return await cmdCheck(flags, cfg, deps, io, json);
    case "scan":
      return await cmdScan(cfg, deps, io, json);
    case "comment":
      return await cmdComment(flags, cfg, deps, io, json);
    case "gate":
      return await cmdGate(flags, cfg, deps, io);
    default:
      io.err(`未知子命令：${command}`);
      io.out(USAGE);
      return 2;
  }
}

function bodyFromFlags(flags: Map<string, string>): string | undefined {
  const file = flags.get("body-file");
  if (file !== undefined) return readFileSync(file, "utf8");
  return flags.get("body");
}

async function cmdCheck(
  flags: Map<string, string>,
  cfg: ReturnType<typeof loadConfig>,
  deps: DedupDeps,
  io: CliIo,
  json: boolean,
): Promise<number> {
  const number = num(flags, "number");
  const title = flags.get("title") ?? "";
  if (number === undefined && title.length === 0) {
    io.err("check 需要 --title 或 --number。");
    return 2;
  }
  const r = await checkAgainstOpen({ title, body: bodyFromFlags(flags), number }, cfg, deps);
  if (json) {
    io.out(JSON.stringify(r, null, 2));
    return 0;
  }
  io.out(renderMatches({ title, number }, r.matches, { embedderId: r.embedderId, corpusSize: r.corpusSize, notes: r.notes, thresholds: cfg.thresholds }));
  return 0;
}

async function cmdScan(
  cfg: ReturnType<typeof loadConfig>,
  deps: DedupDeps,
  io: CliIo,
  json: boolean,
): Promise<number> {
  const r = await scanOpen(cfg, deps);
  if (json) {
    io.out(JSON.stringify(r, null, 2));
    return 0;
  }
  io.out(renderClusters(r.clusters, { embedderId: r.embedderId, corpusSize: r.corpusSize, notes: r.notes, thresholds: cfg.thresholds }));
  return 0;
}

async function cmdComment(
  flags: Map<string, string>,
  cfg: ReturnType<typeof loadConfig>,
  deps: DedupDeps,
  io: CliIo,
  json: boolean,
): Promise<number> {
  const number = num(flags, "number");
  if (number === undefined) {
    io.err("comment 需要 --number <N>。");
    return 2;
  }
  const r = await checkAgainstOpen({ title: "", number }, cfg, deps);
  const body = renderComment({ title: "", number }, r.matches, { embedderId: r.embedderId, corpusSize: r.corpusSize, notes: r.notes, thresholds: cfg.thresholds });
  if (flags.has("dry-run")) {
    io.out(body);
    return 0;
  }
  if (deps.token.length === 0) {
    io.err("缺少 GH_TOKEN/GITHUB_TOKEN，无法写评论。");
    return 2;
  }
  // 无相似项时**不新发评论**：每个新 issue 底下挂一条"没发现重复"是纯噪声。
  // 但此前发过的那条要改写掉（编辑后不再重复了，留着旧结论就是过期信息）——
  // 这就是幂等标记存在的另一个理由：不只是防刷屏，还要能自我更正。
  const existing = await findMarkedComment({ repo: deps.repo, number, body, token: deps.token, fetchImpl: deps.fetchImpl });
  if (existing === null && r.matches.length === 0) {
    io.out(`#${number} 无相似 open issue，未写评论。`);
    return 0;
  }
  const res = await upsertIssueComment({ repo: deps.repo, number, body, token: deps.token, fetchImpl: deps.fetchImpl });
  if (json) io.out(JSON.stringify({ ...res, matches: r.matches.map((m) => m.number) }, null, 2));
  else io.out(`评论${res.action === "created" ? "已创建" : res.action === "updated" ? "已改写" : "无变化"}（#${number}，相似 ${r.matches.length} 条）`);
  return 0;
}

/**
 * 门禁：待查 issue 与其它 open issue 若判为重复，exit 1。
 *
 * **基础设施失败一律放行（fail-open），只有真发现才拦**：这条检查依赖外网 GitHub API 与
 * 可选的向量后端，而本仓库的 CI 已经因为"节点缺一个二进制"整片转红过一次（#568）。
 * 让一次网络抖动拦住所有人的合并，代价远大于漏拦一次重复 issue——
 * 漏拦只是少一次提醒，误拦是所有人停摆。跳过时必须打印原因，不许静默。
 */
async function cmdGate(
  flags: Map<string, string>,
  cfg: ReturnType<typeof loadConfig>,
  deps: DedupDeps,
  io: CliIo,
): Promise<number> {
  let numbers: number[] = [];
  const explicit = flags.get("issues");
  if (explicit !== undefined) {
    numbers = explicit
      .split(",")
      .map((s) => Number(s.trim()))
      .filter((n) => Number.isInteger(n) && n > 0);
  } else {
    const file = flags.get("text-file");
    if (file !== undefined) numbers = closeTargets(readFileSync(file, "utf8"));
  }
  if (numbers.length === 0) {
    io.out("查重门禁：本次 PR 未声明关闭任何 issue（fixes/closes/resolves #N），跳过。");
    return 0;
  }

  const findings: Array<{ from: number; to: number; score: number }> = [];
  try {
    for (const n of numbers) {
      const r = await checkAgainstOpen({ title: "", number: n }, cfg, deps);
      for (const m of r.matches) {
        if (m.verdict === "duplicate") findings.push({ from: n, to: m.number, score: m.score });
      }
    }
  } catch (err) {
    io.err(`查重门禁已跳过（语料/后端不可用：${(err as Error).message}）。**本次 PR 未被拦截**——如需强制，请修复环境后重跑。`);
    return 0;
  }

  if (findings.length === 0) {
    io.out(`查重门禁通过：${numbers.map((n) => `#${n}`).join("、")} 与其余 open issue 无重复档命中。`);
    return 0;
  }
  io.out(`::error::查重门禁：本 PR 关联的 issue 与其它 open issue 判为重复（阈值 ${cfg.thresholds.duplicate}，后端 ${cfg.embed.backend}）：`);
  for (const f of findings) io.out(`  - #${f.from} ≈ #${f.to}（相似度 ${f.score.toFixed(2)}）`);
  io.out("处理方式：确认是否同一问题——是则合并到较早的那条并关闭另一条；否则在 PR 正文写明为什么判定不重复。");
  return 1;
}

function defaultIo(): CliIo {
  return { out: (l) => process.stdout.write(l + "\n"), err: (l) => process.stderr.write(l + "\n") };
}

/** 直接执行（`node src/dedup/cli.ts ...`）时跑 main；被 import（单测）时不跑。 */
const entry = process.argv[1];
if (entry !== undefined && import.meta.url === pathToFileURL(entry).href) {
  process.exit(await main(process.argv.slice(2)));
}
