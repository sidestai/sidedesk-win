import { existsSync, readFileSync, statSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

/**
 * 数据层加载器（#78）：提示词（md）与调参（tuning.json）在文件里，不在代码里。
 * 热加载：按 mtime 缓存——文件一改，下一次读取即生效，**无需编译、无需重启**。
 * 解析顺序：SD_RESOURCES_DIR（宿主拉起时注入）→ 仓库相对路径（开发态）→ 输出目录旁（安装态）。
 */

const MODULE_DIR = dirname(fileURLToPath(import.meta.url));

/** 候选资源目录（按优先级）。 */
export function resourceDirCandidates(): string[] {
  const fromEnv = process.env["SD_RESOURCES_DIR"];
  const envList = fromEnv !== undefined && fromEnv.trim().length > 0 ? [fromEnv.trim()] : [];
  return [
    ...envList,
    resolve(MODULE_DIR, "..", "..", "..", "src", "SideDesk", "resources"), // 仓库开发态
    resolve(process.cwd(), "..", "src", "SideDesk", "resources"),
    resolve(process.cwd(), "src", "SideDesk", "resources"),
    join(process.execPath, "..", "resources"), // 兜底
  ];
}

let resolvedDir: string | null | undefined; // undefined=未解析；null=不存在

export function resourcesDir(): string | null {
  if (resolvedDir !== undefined) return resolvedDir;
  resolvedDir = resourceDirCandidates().find((d) => existsSync(d)) ?? null;
  return resolvedDir;
}

/** 测试用：重置目录解析缓存。 */
export function resetResourcesDir(): void {
  resolvedDir = undefined;
}

interface CacheEntry {
  mtimeMs: number;
  text: string;
}

const cache = new Map<string, CacheEntry>();

/** 相对资源目录读文本（mtime 缓存：文件改动即自动重读）。文件缺失返回 null。 */
export function readResourceText(relPath: string, dir = resourcesDir()): string | null {
  if (dir === null) return null;
  const full = join(dir, relPath);
  try {
    const mtimeMs = statSync(full).mtimeMs;
    const hit = cache.get(full);
    if (hit !== undefined && hit.mtimeMs === mtimeMs) return hit.text;
    const text = readFileSync(full, "utf8");
    cache.set(full, { mtimeMs, text });
    return text;
  } catch {
    return null;
  }
}

/** 读提示词（md）：全量裁剪；缺失返回 fallback（调用方给内置兜底，保证提示词文件损坏时不崩）。 */
export function readPrompt(name: string, fallback: string): string {
  const text = readResourceText(join("prompts", `${name}.md`));
  const trimmed = text?.trim();
  return trimmed !== undefined && trimmed.length > 0 ? trimmed : fallback;
}

/** 读调参（tuning.json）：解析失败返回 {}（调用方逐项回退默认值）。 */
export function readTuning(): Record<string, unknown> {
  const text = readResourceText("tuning.json");
  if (text === null) return {};
  try {
    const parsed: unknown = JSON.parse(text);
    return typeof parsed === "object" && parsed !== null ? (parsed as Record<string, unknown>) : {};
  } catch {
    return {};
  }
}

/** 从 tuning 取数字（缺失/非法时用默认值）。 */
export function tuningNumber(section: string, key: string, fallback: number): number {
  const s = readTuning()[section];
  if (typeof s !== "object" || s === null) return fallback;
  const v = (s as Record<string, unknown>)[key];
  return typeof v === "number" && Number.isFinite(v) ? v : fallback;
}

/** 从 tuning 取字符串数组（缺失/非法时用默认值）。 */
export function tuningStrings(section: string, key: string, fallback: string[]): string[] {
  const s = readTuning()[section];
  if (typeof s !== "object" || s === null) return fallback;
  const v = (s as Record<string, unknown>)[key];
  return Array.isArray(v) && v.every((x) => typeof x === "string") ? (v as string[]) : fallback;
}

/** 从 tuning 取字符串（缺失/非法时用默认值）。 */
export function tuningString(section: string, key: string, fallback: string): string {
  const s = readTuning()[section];
  if (typeof s !== "object" || s === null) return fallback;
  const v = (s as Record<string, unknown>)[key];
  return typeof v === "string" && v.length > 0 ? v : fallback;
}

/** 测试用：清空文件缓存。 */
export function clearResourceCache(): void {
  cache.clear();
}

/** 完整路径（诊断用）。 */
export function resourcePath(relPath: string): string | null {
  const dir = resourcesDir();
  return dir === null ? null : join(dir, relPath);
}
