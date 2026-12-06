import { newToken, sha256 } from "./crypto.ts";
import { type Env, now } from "./env.ts";
import { empty, HttpError, json } from "./http.ts";
import { ipKey, LIMITS, take } from "./limits.ts";

export async function issueToken(request: Request, env: Env): Promise<Response> {
  await take(env, "token", await ipKey(env, request), LIMITS.tokensPerIp);
  const token = newToken();
  await env.DB.prepare("INSERT INTO contributors (token_hash, created_at) VALUES (?1, ?2)").bind(await sha256(token), now()).run();
  return json({ token }, 201);
}

export async function contributor(request: Request, env: Env): Promise<number> {
  const header = request.headers.get("authorization") ?? "";
  const match = /^Bearer (zs5_[A-Za-z0-9_-]{43})$/.exec(header);
  if (!match) throw new HttpError(401, "unauthorized", "Send your contribution token as a Bearer token.");
  const row = await env.DB.prepare("SELECT id FROM contributors WHERE token_hash = ?1 AND revoked_at IS NULL")
    .bind(await sha256(match[1])).first<{ id: number }>();
  if (!row) throw new HttpError(401, "unauthorized", "This contribution token is not valid or was deleted.");
  return row.id;
}

function month(at: number): string {
  return new Date(at * 1000).toISOString().slice(0, 7);
}

export async function listSessions(request: Request, env: Env): Promise<Response> {
  const id = await contributor(request, env);
  const before = Number(new URL(request.url).searchParams.get("before") ?? "0");
  const rows = await env.DB.prepare(
    `SELECT s.id, s.client_session_id, s.release_id, r.title, s.avg_fps, s.p1_fps, s.out_w, s.out_h, s.status, s.created_at
     FROM sessions s JOIN releases r ON r.id = s.release_id
     WHERE s.contributor_id = ?1 AND (?2 = 0 OR s.id < ?2) ORDER BY s.id DESC LIMIT 51`,
  ).bind(id, Number.isInteger(before) && before > 0 ? before : 0).all<{
    id: number; client_session_id: string; release_id: string; title: string; avg_fps: number; p1_fps: number;
    out_w: number; out_h: number; status: string; created_at: number;
  }>();
  const page = rows.results.slice(0, 50);
  return json({
    sessions: page.map((s) => ({
      id: s.id, clientSessionId: s.client_session_id, release: { id: s.release_id, title: s.title },
      month: month(s.created_at), avgFps: s.avg_fps, p1LowFps: s.p1_fps, width: s.out_w, height: s.out_h, status: s.status,
    })),
    next: rows.results.length > 50 ? page[page.length - 1].id : null,
  });
}

const markDirty = `INSERT OR IGNORE INTO dirty_cells (release_id, gpu_id, cpu_id, res_bucket, settings_id)
  SELECT release_id, gpu_id, cpu_id, res_bucket, settings_id FROM sessions`;

export async function deleteSession(request: Request, env: Env, sessionId: number): Promise<Response> {
  const id = await contributor(request, env);
  const results = await env.DB.batch([
    env.DB.prepare(`${markDirty} WHERE id = ?1 AND contributor_id = ?2`).bind(sessionId, id),
    env.DB.prepare("DELETE FROM sessions WHERE id = ?1 AND contributor_id = ?2").bind(sessionId, id),
  ]);
  if ((results[1].meta.changes ?? 0) === 0) throw new HttpError(404, "not_found", "No session with that id was sent with this token.");
  return empty();
}

export async function deleteContributor(request: Request, env: Env): Promise<Response> {
  const id = await contributor(request, env);
  await env.DB.batch([
    env.DB.prepare(`${markDirty} WHERE contributor_id = ?1`).bind(id),
    env.DB.prepare("DELETE FROM sessions WHERE contributor_id = ?1").bind(id),
    env.DB.prepare("UPDATE contributors SET revoked_at = ?2 WHERE id = ?1").bind(id, now()),
  ]);
  return empty();
}
