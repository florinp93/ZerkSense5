import { DAY, type Env, now, today } from "./env.ts";

interface Cell {
  release_id: string;
  gpu_id: number;
  cpu_id: number;
  res_bucket: number;
  settings_id: number;
}

interface Row {
  id: number;
  contributor_id: number;
  avg_fps: number;
  p1_fps: number;
  gpu_avg: number | null;
  created_at: number;
  status: string;
}

export const OUTLIER_MIN = 8;
export const PER_CONTRIBUTOR = 3;
const RETENTION = 3 * 365 * DAY;

export function quantile(sorted: number[], q: number): number {
  if (sorted.length === 1) return sorted[0];
  const position = (sorted.length - 1) * q;
  const low = Math.floor(position);
  const high = Math.ceil(position);
  return sorted[low] + (sorted[high] - sorted[low]) * (position - low);
}

function round(value: number): number {
  return Math.round(value * 10) / 10;
}

export function outliers(rows: { id: number; avg_fps: number }[]): Set<number> {
  const flagged = new Set<number>();
  if (rows.length < OUTLIER_MIN) return flagged;
  const values = rows.map((r) => r.avg_fps).sort((a, b) => a - b);
  const median = quantile(values, 0.5);
  const mad = quantile(values.map((v) => Math.abs(v - median)).sort((a, b) => a - b), 0.5);
  if (mad === 0) return flagged;
  for (const r of rows) if ((0.6745 * Math.abs(r.avg_fps - median)) / mad > 3.5) flagged.add(r.id);
  return flagged;
}

export function capPerContributor<T extends { contributor_id: number; created_at: number }>(rows: T[]): T[] {
  const kept = new Map<number, number>();
  return [...rows]
    .sort((a, b) => b.created_at - a.created_at)
    .filter((r) => {
      const n = kept.get(r.contributor_id) ?? 0;
      kept.set(r.contributor_id, n + 1);
      return n < PER_CONTRIBUTOR;
    });
}

const where = "release_id = ?1 AND gpu_id = ?2 AND cpu_id = ?3 AND res_bucket = ?4 AND settings_id = ?5";

function key(cell: Cell): unknown[] {
  return [cell.release_id, cell.gpu_id, cell.cpu_id, cell.res_bucket, cell.settings_id];
}

async function recompute(env: Env, cell: Cell): Promise<void> {
  const db = env.DB;
  const rows = (await db.prepare(
    `SELECT id, contributor_id, avg_fps, p1_fps, gpu_avg, created_at, status FROM sessions WHERE ${where} AND status IN ('accepted', 'outlier')`,
  ).bind(...key(cell)).all<Row>()).results;
  const flagged = outliers(rows);
  const writes: D1PreparedStatement[] = [];
  const toOutlier = rows.filter((r) => flagged.has(r.id) && r.status !== "outlier").map((r) => r.id);
  const toAccepted = rows.filter((r) => !flagged.has(r.id) && r.status !== "accepted").map((r) => r.id);
  if (toOutlier.length > 0) writes.push(db.prepare(`UPDATE sessions SET status = 'outlier' WHERE id IN (${toOutlier.join(",")})`));
  if (toAccepted.length > 0) writes.push(db.prepare(`UPDATE sessions SET status = 'accepted' WHERE id IN (${toAccepted.join(",")})`));

  const used = capPerContributor(rows.filter((r) => !flagged.has(r.id)));
  if (used.length === 0) {
    writes.push(db.prepare(`DELETE FROM aggregates WHERE ${where}`).bind(...key(cell)));
  } else {
    const avg = used.map((r) => r.avg_fps).sort((a, b) => a - b);
    const p1 = used.map((r) => r.p1_fps).sort((a, b) => a - b);
    const gpu = used.map((r) => r.gpu_avg).filter((v): v is number => v !== null);
    writes.push(db.prepare(
      `INSERT INTO aggregates (release_id, gpu_id, cpu_id, res_bucket, settings_id, n_sessions, n_contributors,
         avg_p25, avg_p50, avg_p75, p1_p25, p1_p50, p1_p75, gpu_avg, newest, updated_at)
       VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14, ?15, ?16)
       ON CONFLICT (release_id, gpu_id, cpu_id, res_bucket, settings_id) DO UPDATE SET
         n_sessions = excluded.n_sessions, n_contributors = excluded.n_contributors,
         avg_p25 = excluded.avg_p25, avg_p50 = excluded.avg_p50, avg_p75 = excluded.avg_p75,
         p1_p25 = excluded.p1_p25, p1_p50 = excluded.p1_p50, p1_p75 = excluded.p1_p75,
         gpu_avg = excluded.gpu_avg, newest = excluded.newest, updated_at = excluded.updated_at`,
    ).bind(
      ...key(cell), used.length, new Set(used.map((r) => r.contributor_id)).size,
      round(quantile(avg, 0.25)), round(quantile(avg, 0.5)), round(quantile(avg, 0.75)),
      round(quantile(p1, 0.25)), round(quantile(p1, 0.5)), round(quantile(p1, 0.75)),
      gpu.length > 0 ? round(gpu.reduce((a, b) => a + b, 0) / gpu.length) : null,
      Math.max(...used.map((r) => r.created_at)), now(),
    ));
  }
  writes.push(db.prepare(`DELETE FROM dirty_cells WHERE ${where}`).bind(...key(cell)));
  await db.batch(writes);
}

export async function aggregate(env: Env, limit = 100): Promise<number> {
  const cells = (await env.DB.prepare("SELECT release_id, gpu_id, cpu_id, res_bucket, settings_id FROM dirty_cells LIMIT ?1")
    .bind(limit).all<Cell>()).results;
  for (const cell of cells) await recompute(env, cell);
  return cells.length;
}

export async function housekeeping(env: Env): Promise<void> {
  const db = env.DB;
  const cutoff = now() - RETENTION;
  await db.batch([
    db.prepare(
      `INSERT OR IGNORE INTO dirty_cells (release_id, gpu_id, cpu_id, res_bucket, settings_id)
       SELECT release_id, gpu_id, cpu_id, res_bucket, settings_id FROM sessions WHERE created_at < ?1`,
    ).bind(cutoff),
    db.prepare("DELETE FROM sessions WHERE created_at < ?1").bind(cutoff),
    db.prepare("DELETE FROM rate_limits WHERE day < ?1").bind(today()),
    db.prepare(
      `INSERT OR IGNORE INTO dirty_cells (release_id, gpu_id, cpu_id, res_bucket, settings_id)
       SELECT s.release_id, s.gpu_id, s.cpu_id, s.res_bucket, s.settings_id FROM sessions s
       JOIN hardware_models c ON c.id = s.cpu_id JOIN hardware_models g ON g.id = s.gpu_id
       WHERE s.status = 'pending' AND c.status = 'accepted' AND g.status = 'accepted'`,
    ),
    db.prepare(
      `UPDATE sessions SET status = 'accepted' WHERE status = 'pending'
       AND cpu_id IN (SELECT id FROM hardware_models WHERE status = 'accepted')
       AND gpu_id IN (SELECT id FROM hardware_models WHERE status = 'accepted')`,
    ),
    db.prepare(
      `DELETE FROM sessions WHERE status = 'pending'
       AND (cpu_id IN (SELECT id FROM hardware_models WHERE status = 'rejected') OR gpu_id IN (SELECT id FROM hardware_models WHERE status = 'rejected'))`,
    ),
  ]);
}
