import { capPerContributor, quantile } from "./aggregate.ts";
import { DAY, type Env, now } from "./env.ts";
import { modelClass } from "./classes.ts";
import { cleanName, gpuName, RES, resBucket } from "./hardware.ts";
import { HttpError, json } from "./http.ts";

export const TIERS = [
  { tier: 1, sessions: 5, contributors: 3, label: "Measured on matching hardware", similarity: "same-gpu-same-cpu" },
  { tier: 2, sessions: 8, contributors: 4, label: "Measured on the same GPU", similarity: "same-gpu-similar-cpu" },
  { tier: 3, sessions: 12, contributors: 5, label: "Estimated from similar hardware", similarity: "similar-gpu-similar-cpu" },
] as const;

const CACHE_SECONDS = 3600;

export interface Model {
  id: number;
  perf_class: number | null;
  score?: number | null;
}

export interface Row {
  release_id: string;
  gpu_id: number;
  cpu_id: number;
  contributor_id: number;
  avg_fps: number;
  p1_fps: number;
  created_at: number;
  gpu_class: number | null;
  gpu_score?: number | null;
  cpu_class: number | null;
  preset: string | null;
  upscaler: string | null;
  frame_gen: string | null;
}

export interface Query {
  gpu: string;
  cpu: string;
  laptop: boolean;
  width: number;
  height: number;
  frameGen: boolean;
}

function round(value: number): number {
  return Math.round(value * 10) / 10;
}

function month(seconds: number): string {
  return new Date(seconds * 1000).toISOString().slice(0, 7);
}

function common(values: (string | null)[]): string | null {
  const counts = new Map<string, number>();
  for (const v of values) if (v) counts.set(v, (counts.get(v) ?? 0) + 1);
  let best: string | null = null;
  for (const [v, n] of counts) if (best === null || n > counts.get(best)!) best = v;
  return best;
}

function near(a: number | null, b: number | null): boolean {
  return a !== null && b !== null && Math.abs(a - b) <= 1;
}

function usesFrameGen(value: string | null): boolean {
  return value !== null && value !== "" && value !== "off" && value !== "false" && value !== "0";
}

export function parseQuery(url: URL): Query {
  const p = url.searchParams;
  const gpu = (p.get("gpu") ?? "").trim();
  const cpu = (p.get("cpu") ?? "").trim();
  if (gpu.length === 0 || gpu.length > 80 || cpu.length > 80) throw new HttpError(422, "invalid_query", "gpu is required, gpu and cpu at most 80 characters");
  const width = Number(p.get("w"));
  const height = Number(p.get("h"));
  if (!Number.isInteger(width) || !Number.isInteger(height) || width < 640 || width > 15360 || height < 360 || height > 8640)
    throw new HttpError(422, "invalid_query", "w and h must be a resolution between 640 x 360 and 15360 x 8640");
  return { gpu, cpu, laptop: p.get("laptop") === "1", width, height, frameGen: p.get("fg") === "1" };
}

export function summary(used: Row[], fps: number[], low: number[]) {
  fps.sort((a, b) => a - b);
  low.sort((a, b) => a - b);
  return {
    fps: { p25: round(quantile(fps, 0.25)), p50: round(quantile(fps, 0.5)), p75: round(quantile(fps, 0.75)) },
    p1Low: { p25: round(quantile(low, 0.25)), p50: round(quantile(low, 0.5)), p75: round(quantile(low, 0.75)) },
    sessions: used.length,
    contributors: new Set(used.map((r) => r.contributor_id)).size,
    newest: month(Math.max(...used.map((r) => r.created_at))),
    settings: { preset: common(used.map((r) => r.preset)), upscaler: common(used.map((r) => r.upscaler)), frameGen: common(used.map((r) => r.frame_gen)) },
  };
}

export type Prediction = ReturnType<typeof summary> & { tier: number; label: string; similarity: string; confidence: string };

export interface Fallback {
  classWindow: number;
  pick(rows: Row[], gpu: Model | null, cpu: Model | null): Prediction | null;
}

export const fallback: { current: Fallback | null } = { current: null };

export function pick(rows: Row[], gpu: Model | null, cpu: Model | null, at: number) {
  const ladder = [
    (r: Row) => gpu !== null && r.gpu_id === gpu.id && cpu !== null && r.cpu_id === cpu.id,
    (r: Row) => gpu !== null && r.gpu_id === gpu.id && (cpu === null || cpu.perf_class === null || r.cpu_class === null || near(r.cpu_class, cpu.perf_class)),
    (r: Row) => gpu !== null && cpu !== null && near(r.gpu_class, gpu.perf_class) && near(r.cpu_class, cpu.perf_class),
  ];
  for (let i = 0; i < TIERS.length; i++) {
    const t = TIERS[i];
    const used = capPerContributor(rows.filter(ladder[i]));
    const contributors = new Set(used.map((r) => r.contributor_id)).size;
    if (used.length < t.sessions || contributors < t.contributors) continue;
    const recent = at - Math.max(...used.map((r) => r.created_at)) <= 183 * DAY;
    return {
      tier: t.tier,
      label: t.label,
      similarity: t.similarity,
      ...summary(used, used.map((r) => r.avg_fps), used.map((r) => r.p1_fps)),
      confidence: t.tier <= 2 && contributors >= 15 && recent ? "high" : "medium",
    };
  }
  return fallback.current?.pick(rows, gpu, cpu) ?? null;
}

async function model(db: D1Database, kind: "cpu" | "gpu", name: string, laptop: boolean): Promise<Model | null> {
  if (!name) return null;
  const row = await db.prepare("SELECT id, perf_class, score FROM hardware_models WHERE kind = ?1 AND name = ?2 AND laptop = ?3 AND status = 'accepted'")
    .bind(kind, name, laptop ? 1 : 0).first<Model>();
  const spec = modelClass(kind, name, laptop);
  const perfClass = row?.perf_class ?? spec?.perfClass ?? null;
  const score = row?.score ?? spec?.score ?? null;
  if (row) return { id: row.id, perf_class: perfClass, score };
  return perfClass === null ? null : { id: 0, perf_class: perfClass, score };
}

export async function predictions(request: Request, env: Env, ctx?: ExecutionContext): Promise<Response> {
  const q = parseQuery(new URL(request.url));
  const laptop = q.laptop || /laptop|mobile|max-q/i.test(q.gpu);
  const gpu = await model(env.DB, "gpu", gpuName(q.gpu), laptop);
  const cpu = await model(env.DB, "cpu", cleanName(q.cpu), false);
  const bucket = resBucket(q.width, q.height);
  const cacheKey = new Request(`https://cache.zs5/v1/predictions/${gpu?.id ?? 0}-${gpu?.perf_class ?? "x"}-${gpu?.score ?? "x"}/${cpu?.id ?? 0}-${cpu?.perf_class ?? "x"}/${bucket}/${q.frameGen ? 1 : 0}`);
  const cache = typeof caches === "undefined" ? null : caches.default;
  const cached = cache ? await cache.match(cacheKey) : undefined;
  if (cached) return cached;

  const body = { resolution: bucket, matched: { gpu: gpu !== null, cpu: cpu !== null }, releases: [] as unknown[] };
  if (gpu !== null && bucket !== RES.other) {
    const classes = gpu.perf_class !== null;
    const rows = (await env.DB.prepare(
      `SELECT s.release_id, s.gpu_id, s.cpu_id, s.contributor_id, s.avg_fps, s.p1_fps, s.created_at,
         g.perf_class AS gpu_class, g.score AS gpu_score, c.perf_class AS cpu_class, sp.preset, sp.upscaler, sp.frame_gen
       FROM sessions s
       JOIN hardware_models g ON g.id = s.gpu_id
       JOIN hardware_models c ON c.id = s.cpu_id
       JOIN releases r ON r.id = s.release_id
       LEFT JOIN settings_profiles sp ON sp.id = s.settings_id
       WHERE s.res_bucket = ?1 AND s.status = 'accepted' AND r.kind = 'native' AND g.laptop = ?2
         AND (s.gpu_id = ?3 OR (?4 = 1 AND g.perf_class BETWEEN ?5 - ?6 AND ?5 + ?6))`,
    ).bind(bucket, laptop ? 1 : 0, gpu.id, classes ? 1 : 0, gpu.perf_class ?? 0, fallback.current?.classWindow ?? 1).all<Row>()).results
      .filter((r) => usesFrameGen(r.frame_gen) === q.frameGen);
    const byRelease = new Map<string, Row[]>();
    for (const r of rows) byRelease.set(r.release_id, [...(byRelease.get(r.release_id) ?? []), r]);
    const at = now();
    const found: { release: string; prediction: NonNullable<ReturnType<typeof pick>> }[] = [];
    for (const [release, list] of byRelease) {
      const prediction = pick(list, gpu, cpu, at);
      if (prediction) found.push({ release, prediction });
    }
    if (found.length > 0) {
      const ids = found.map((f) => f.release);
      const marks = ids.map((_, i) => `?${i + 1}`).join(",");
      const titles = new Map((await env.DB.prepare(`SELECT id, title FROM releases WHERE id IN (${marks})`).bind(...ids)
        .all<{ id: string; title: string }>()).results.map((r) => [r.id, r.title]));
      const external = new Map<string, Record<string, string[]>>();
      for (const r of (await env.DB.prepare(`SELECT release_id, provider, value FROM release_ids WHERE release_id IN (${marks})`).bind(...ids)
        .all<{ release_id: string; provider: string; value: string }>()).results) {
        const entry = external.get(r.release_id) ?? {};
        (entry[r.provider] ??= []).push(r.value);
        external.set(r.release_id, entry);
      }
      body.releases = found.map((f) => ({ release: f.release, title: titles.get(f.release) ?? "", ids: external.get(f.release) ?? {}, ...f.prediction }));
    }
  }
  const response = json(body, 200, { "cache-control": `public, max-age=${CACHE_SECONDS}` });
  if (cache) {
    const put = cache.put(cacheKey, response.clone());
    if (ctx) ctx.waitUntil(put);
    else await put;
  }
  return response;
}
