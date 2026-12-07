import { newId } from "./crypto.ts";
import { type Env, now } from "./env.ts";
import { HttpError, json, readJson } from "./http.ts";
import { ipKey, LIMITS, take } from "./limits.ts";

const providers: Record<string, RegExp> = {
  steam: /^\d{1,10}$/,
  gog: /^\d{1,12}$/,
  epic: /^[0-9A-Za-z_:.-]{1,80}$/,
  pcgw: /^[^\u0000-\u001f]{1,200}$/,
  serial: /^[A-Z]{2,6}-?\d{3,6}$/,
  rom: /^[a-z0-9]{2,10}:[0-9a-f]{40}$/,
  port: /^[^\u0000-\u001f]{1,120}$/,
};

const stores = ["steam", "gog", "epic"];

interface ResolveItem {
  ids: Record<string, string>;
  title: string | null;
  platform: string;
  kind: "native" | "emulated";
  port: boolean;
}

function parseItem(value: unknown, index: number): ResolveItem {
  const field = `items[${index}]`;
  if (value === null || typeof value !== "object" || Array.isArray(value)) throw new HttpError(422, "invalid_release", `${field}: must be an object`);
  const item = value as Record<string, unknown>;
  const ids: Record<string, string> = {};
  const raw = item.ids;
  if (raw === null || typeof raw !== "object" || Array.isArray(raw)) throw new HttpError(422, "invalid_release", `${field}.ids: must be an object`);
  for (const [provider, v] of Object.entries(raw as Record<string, unknown>)) {
    const pattern = providers[provider];
    if (!pattern) throw new HttpError(422, "invalid_release", `${field}.ids.${provider}: unknown provider`);
    if (typeof v !== "string" || !pattern.test(v)) throw new HttpError(422, "invalid_release", `${field}.ids.${provider}: unexpected format`);
    ids[provider] = v;
  }
  if (Object.keys(ids).length === 0) throw new HttpError(422, "invalid_release", `${field}.ids: needs at least one id`);
  if (ids.port !== undefined && Object.keys(ids).length > 1) throw new HttpError(422, "invalid_release", `${field}.ids.port: a port is identified by its port id alone`);
  const platform = typeof item.platform === "string" ? item.platform : "pc";
  if (!/^[a-z0-9]{2,10}$/.test(platform)) throw new HttpError(422, "invalid_release", `${field}.platform: unexpected format`);
  const title = typeof item.title === "string" ? item.title.trim().replace(/\s+/g, " ") : null;
  if (title !== null && (title.length === 0 || title.length > 120 || /[\u0000-\u001f]/.test(title)))
    throw new HttpError(422, "invalid_release", `${field}.title: must be 1-120 characters`);
  const port = ids.port !== undefined;
  if (port && platform !== "pc") throw new HttpError(422, "invalid_release", `${field}.platform: a port runs on pc`);
  return { ids, title, platform, kind: platform === "pc" && !ids.serial && !ids.rom ? "native" : "emulated", port };
}

export async function resolveReleases(request: Request, env: Env): Promise<Response> {
  const body = (await readJson(request)) as { items?: unknown };
  if (!Array.isArray(body?.items) || body.items.length === 0 || body.items.length > 100)
    throw new HttpError(422, "invalid_release", "items: must be a list of 1-100 games");
  const items = body.items.map(parseItem);
  const ip = await ipKey(env, request);
  const results = [];
  for (const item of items) {
    const pairs = Object.entries(item.ids);
    let release: { id: string; title: string } | null = null;
    const store = stores.some((s) => item.ids[s] !== undefined);
    for (const [provider, value] of pairs) {
      const found = await env.DB.prepare(
        "SELECT r.id, r.title, r.port FROM release_ids i JOIN releases r ON r.id = i.release_id WHERE i.provider = ?1 AND i.value = ?2",
      ).bind(provider, value).first<{ id: string; title: string; port: number }>();
      if (!found || (found.port === 1 && !item.port && store)) continue;
      release = { id: found.id, title: found.title };
      break;
    }
    if (!release && item.title) {
      await take(env, "release", ip, LIMITS.releasesPerIp);
      const gameId = newId("g_");
      const releaseId = newId("r_");
      const at = now();
      await env.DB.batch([
        env.DB.prepare("INSERT INTO games (id, title, created_at) VALUES (?1, ?2, ?3)").bind(gameId, item.title, at),
        env.DB.prepare("INSERT INTO releases (id, game_id, title, platform, kind, port, pcgw_page, created_at) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8)")
          .bind(releaseId, gameId, item.title, item.platform, item.kind, item.port ? 1 : 0, item.ids.pcgw ?? null, at),
      ]);
      release = { id: releaseId, title: item.title };
    }
    if (release) {
      const link = pairs.map(([provider, value]) =>
        env.DB.prepare("INSERT INTO release_ids (provider, value, release_id) VALUES (?1, ?2, ?3) ON CONFLICT DO NOTHING").bind(provider, value, release!.id));
      await env.DB.batch(link);
    }
    results.push({ ids: item.ids, release: release?.id ?? null, title: release?.title ?? null });
  }
  return json({ results });
}
