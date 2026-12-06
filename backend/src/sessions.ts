import { contributor } from "./contributors.ts";
import { sha256 } from "./crypto.ts";
import { DAY, type Env, now, secondsToMidnight, today } from "./env.ts";
import { cleanName, cpuLooksReal, cpuVendor, gpuLooksReal, gpuName, gpuVendor, modelId, profileId, resBucket } from "./hardware.ts";
import { HttpError, json, readJson } from "./http.ts";
import { ipKey, LIMITS, take } from "./limits.ts";
import { type SessionPayload, validateSession } from "./validate.ts";

async function fingerprint(p: SessionPayload): Promise<string> {
  if (!p.graphics.settings || p.graphics.settings.length === 0) return p.graphics.fingerprint;
  const canonical = p.graphics.settings
    .map((s) => `${s.concept}=${s.value.toLowerCase()}`)
    .sort()
    .join(";");
  return (await sha256(canonical)).slice(0, 24);
}

async function settingsId(db: D1Database, p: SessionPayload): Promise<number> {
  const g = p.graphics;
  const print = await fingerprint(p);
  if (!print && !g.preset && !g.upscaler && !g.frameGen && !g.rayTracing && !g.api) return 0;
  const key = [p.release.id, print, g.preset, g.upscaler, g.upscalerQuality, g.frameGen, g.rayTracing, g.api];
  const select = db.prepare(
    `SELECT id FROM settings_profiles WHERE release_id = ?1 AND fingerprint = ?2 AND preset = ?3 AND upscaler = ?4
     AND upscaler_quality = ?5 AND frame_gen = ?6 AND ray_tracing = ?7 AND api = ?8`,
  ).bind(...key);
  const existing = await select.first<{ id: number }>();
  if (existing) return existing.id;
  const settings = g.settings ? JSON.stringify([...g.settings].sort((a, b) => a.concept.localeCompare(b.concept))) : null;
  const created = await db.prepare(
    `INSERT INTO settings_profiles (release_id, fingerprint, preset, upscaler, upscaler_quality, frame_gen, ray_tracing, api, coverage, settings_json)
     VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10) ON CONFLICT DO NOTHING RETURNING id`,
  ).bind(...key, g.coverage, settings).first<{ id: number }>();
  return created?.id ?? (await select.first<{ id: number }>())!.id;
}

async function versionId(db: D1Database, release: string, version: string | null): Promise<number | null> {
  if (!version) return null;
  const select = db.prepare("SELECT id FROM game_versions WHERE release_id = ?1 AND version = ?2").bind(release, version);
  const existing = await select.first<{ id: number }>();
  if (existing) return existing.id;
  const created = await db.prepare("INSERT INTO game_versions (release_id, version) VALUES (?1, ?2) ON CONFLICT DO NOTHING RETURNING id")
    .bind(release, version).first<{ id: number }>();
  return created?.id ?? (await select.first<{ id: number }>())!.id;
}

async function emulatorId(db: D1Database, emulator: SessionPayload["emulator"]): Promise<number | null> {
  if (!emulator) return null;
  const select = db.prepare("SELECT id FROM emulator_versions WHERE emulator = ?1 AND version = ?2").bind(emulator.name, emulator.version);
  const existing = await select.first<{ id: number }>();
  if (existing) return existing.id;
  const created = await db.prepare("INSERT INTO emulator_versions (emulator, version) VALUES (?1, ?2) ON CONFLICT DO NOTHING RETURNING id")
    .bind(emulator.name, emulator.version).first<{ id: number }>();
  return created?.id ?? (await select.first<{ id: number }>())!.id;
}

function contentKey(p: SessionPayload): string {
  const s = p.summary;
  return JSON.stringify([p.release.id, s.activeSeconds, s.frames, s.avgFps, s.medianFps, s.p1LowFps, s.p01LowFps, s.stutters, s.cpuAvg, s.gpuAvg, s.vramPeakMb]);
}

export async function submitSession(request: Request, env: Env): Promise<Response> {
  const contributorId = await contributor(request, env);
  const payload = validateSession(await readJson(request));

  const duplicate = await env.DB.prepare("SELECT id, status FROM sessions WHERE contributor_id = ?1 AND client_session_id = ?2")
    .bind(contributorId, payload.clientSessionId).first<{ id: number; status: string }>();
  if (duplicate) return json({ id: duplicate.id, status: duplicate.status, duplicate: true });

  const hash = await sha256(contentKey(payload));
  if (await env.DB.prepare("SELECT 1 FROM sessions WHERE content_hash = ?1").bind(hash).first())
    throw new HttpError(409, "duplicate_content", "A session with exactly these numbers was already sent.");

  const release = await env.DB.prepare("SELECT kind FROM releases WHERE id = ?1").bind(payload.release.id).first<{ kind: string }>();
  if (!release) throw new HttpError(422, "unknown_release", "release.id: not a known release. Resolve the game first.");
  if ((release.kind === "emulated") !== (payload.emulator !== null))
    throw new HttpError(422, "invalid_session", release.kind === "emulated" ? "emulator: required for an emulated release" : "emulator: must be empty for a PC release");

  const dayStart = today() * DAY;
  const budget = Number(env.DAILY_SESSION_BUDGET ?? "6000");
  const counts = await env.DB.prepare(
    "SELECT COUNT(*) AS total, SUM(contributor_id = ?2) AS mine FROM sessions WHERE created_at >= ?1",
  ).bind(dayStart, contributorId).first<{ total: number; mine: number | null }>();
  if ((counts?.total ?? 0) >= budget)
    throw new HttpError(503, "budget_reached", "The community server takes no more sessions today. Keep it queued and try again later.", { "retry-after": String(secondsToMidnight()) });
  if ((counts?.mine ?? 0) >= LIMITS.sessionsPerToken)
    throw new HttpError(429, "rate_limited", "This token has sent the most sessions allowed today.", { "retry-after": String(secondsToMidnight()) });
  await take(env, "session", await ipKey(env, request), LIMITS.sessionsPerIp);

  const h = payload.hardware;
  const cpuName = cleanName(h.cpu);
  const cpuMaker = cpuVendor(cpuName);
  const cpu = await modelId(env.DB, "cpu", cpuName, cpuMaker, null, false, cpuLooksReal(cpuName, cpuMaker));
  const gpuShort = gpuName(h.gpu);
  const gpuMaker = gpuVendor(h.gpuDeviceId ?? undefined, h.gpu);
  const laptop = h.laptop || /laptop|mobile|max-q/i.test(h.gpu);
  const gpu = await modelId(env.DB, "gpu", gpuShort, gpuMaker, h.gpuDeviceId?.toLowerCase() ?? null, laptop, gpuLooksReal(gpuShort, gpuMaker));
  if (cpu.status === "rejected" || gpu.status === "rejected")
    throw new HttpError(422, "unsupported_hardware", "This hardware is not counted in community results.");
  const hwProfile = await profileId(env.DB, cpu.id, gpu.id, h.vramMb, h.ramGb, h.ramMhz);
  const settings = await settingsId(env.DB, payload);
  const version = await versionId(env.DB, payload.release.id, payload.release.gameVersion);
  const emulator = await emulatorId(env.DB, payload.emulator);
  const bucket = resBucket(payload.display.width, payload.display.height);
  const status = cpu.status === "accepted" && gpu.status === "accepted" ? "accepted" : "pending";
  const s = payload.summary;

  const results = await env.DB.batch([
    env.DB.prepare(
      `INSERT INTO sessions (contributor_id, client_session_id, content_hash, release_id, version_id, hw_profile_id, cpu_id, gpu_id, settings_id,
         emulator_version_id, res_bucket, os, driver, out_w, out_h, refresh, render_w, render_h, active_s, frames, avg_fps, median_fps, p1_fps, p01_fps,
         displayed_fps, emu_speed, stutters, cpu_avg, gpu_avg, vram_peak, quality_json, status, created_at)
       VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14, ?15, ?16, ?17, ?18, ?19, ?20, ?21, ?22, ?23, ?24, ?25, ?26, ?27, ?28, ?29, ?30, ?31, ?32, ?33)
       ON CONFLICT DO NOTHING RETURNING id`,
    ).bind(
      contributorId, payload.clientSessionId, hash, payload.release.id, version, hwProfile, cpu.id, gpu.id, settings,
      emulator, bucket, h.os, h.driver, payload.display.width, payload.display.height, payload.display.refresh,
      payload.graphics.renderWidth, payload.graphics.renderHeight, s.activeSeconds, s.frames, s.avgFps, s.medianFps, s.p1LowFps, s.p01LowFps,
      s.displayedFps, payload.emulator?.speed ?? null, s.stutters, s.cpuAvg, s.gpuAvg, s.vramPeakMb, s.quality ? JSON.stringify(s.quality) : null, status, now(),
    ),
    env.DB.prepare("INSERT OR IGNORE INTO dirty_cells (release_id, gpu_id, cpu_id, res_bucket, settings_id) VALUES (?1, ?2, ?3, ?4, ?5)")
      .bind(payload.release.id, gpu.id, cpu.id, bucket, settings),
  ]);
  const inserted = (results[0].results as { id: number }[] | undefined)?.[0];
  if (!inserted) throw new HttpError(409, "duplicate_content", "A session with exactly these numbers was already sent.");
  return json({ id: inserted.id, status }, 201);
}
