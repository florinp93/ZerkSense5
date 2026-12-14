# 8. Community backend

**Accepted 2026-12-05.** Cloudflare Workers + D1. Lives in `backend/` of this repo
(TypeScript, `wrangler`); the desktop app never holds database credentials.
Phase 12 is built and tested; see [backend/README.md](../../backend/README.md).
Deployed by hand with wrangler to `https://zerksense5-community.florin-basa.workers.dev`;
no GitHub Actions deploy or custom domain yet.

Changes from the sketch below, made while building phase 12:

- Cells and aggregates are keyed by CPU model (`cpu_id`) instead of a CPU
  class, because classes need the performance scores of phase 14. Sessions
  carry `cpu_id`, `gpu_id` and `res_bucket` directly so cells need no join.
  `settings_id` is `0` when a session has no settings profile.
- Hardware models from known vendors and families are accepted automatically;
  everything else waits as `pending` for review (SQL in the backend README).
  The daily job moves pending sessions once their models are accepted or
  rejected.
- Outliers use the modified z-score (0.6745 × |x − median| / MAD > 3.5).
- Per-token and global daily limits count today's rows in `sessions`; only the
  per-IP limits use `rate_limits` rows.
- The settings fingerprint is computed on the server from the settings list
  when one is sent.
- `/releases/resolve` creates a release when the game is unknown and a title is
  given, and links extra ids only when they are not mapped yet.
- `/predictions` is `GET /v1/predictions?gpu=&cpu=&laptop=&w=&h=&fg=`, not a
  POST batch. It takes hardware model names and a resolution only, with no
  token and no release list, and returns every release that clears the ladder
  minimums with its external ids; the client matches its library locally, so
  the server never learns what a player owns. Responses are cached for 1 h in
  the Cache API, keyed by GPU id, CPU id, resolution bucket and frame
  generation. Tier 3 uses `hardware_models.perf_class` from `classes.ts`, set
  when a model is first seen and recomputed by the daily cron; hardware not
  in the database yet is classed from the same table. Tier 4 (score-based) is
  not built.
- Releases carry a `port` flag (migration 0003, an added column: D1 refused
  rebuilding `releases` because other tables reference it) for recompiled and
  fan PC ports; they stay `native`. The client sends `ids: { port: <game> }` alone; the release is
  titled "<game> (PC port)". A request with a Steam, GOG or Epic id never
  resolves to a port, so an official copy gets its own release even when the
  PCGamingWiki page already points at the port. Ports get predictions like
  any native release, matched by their port id.
- Not built yet: catalog, results, recommendations, knowledge packs and
  proposals (later phases).

## Free-tier quotas (checked 2026-12-01)

| Limit (Workers Free) | Value |
| --- | --- |
| Worker requests | 100,000 / day, reset 00:00 UTC; error 1027 above |
| Worker CPU | 10 ms per invocation (I/O wait not counted) |
| Subrequests | 50 per request |
| D1 rows read | 5,000,000 / day |
| D1 rows written | 100,000 / day (each index entry counts as a write) |
| D1 storage | 500 MB per database, 5 GB per account, 10 databases |
| Enforcement | since 2026-09-01 D1 queries **fail** when daily limits are exceeded |

Consequences:

- Writes are the tightest budget. A submission costs ≈ 1 session row + 1
  segment row + their index entries (~3 each) + 1 contribution row ≈ 8-10
  row writes. Ceiling ≈ 8,000-10,000 submissions/day, minus aggregation
  writes. The Worker enforces a global daily submission budget (e.g. 6,000)
  and returns `503 + Retry-After` to clients past it; clients queue locally.
- Reads go through the Cache API (`caches.default`) with long TTLs for
  aggregates (1-6 h) and catalog results (24 h). Prediction requests are keyed
  by `(release, gpuClass, cpuClass, resolution bucket, preset)` so many users
  hit the same cached response.
- 100k requests/day is the real cap at scale. Clients batch: one
  `/predictions` call per screen with up to 50 releases; knowledge packs fetched
  once per day; Discover queries debounced 300 ms.
- Migration path: the API is the contract. D1 can be replaced by Postgres
  (Neon/Supabase/self-hosted) behind the same Worker, or the Worker by any
  HTTP service. Paid Workers ($5/month) removes the daily caps; that is the
  first step if usage outgrows the free tier.

## API v1

Base `https://api.<domain>/v1`. JSON, gzip. Every request carries
`X-ZS5-Client: <version>` and `X-ZS5-Schema: 1`. Unknown schema -> `426`.

| Method | Path | Purpose |
| --- | --- | --- |
| GET | `/catalog/search?q=&platform=&genre=&year=&page=` | Discover search (IGDB-backed + local releases) |
| GET | `/releases/{id}` | metadata, platforms, sysreqs, PCGW link, technologies |
| POST | `/releases/resolve` | map external IDs (steam, gog, serial, hash, pcgw) to release IDs; batch ≤ 100 |
| GET | `/predictions?gpu=&cpu=&laptop=&w=&h=&fg=` | every release with a prediction for a hardware profile and resolution, matched to the library on the client; see document 10 (not public) |
| GET | `/releases/{id}/results?gpu=&res=&preset=&upscaler=&fg=&page=` | community results browser |
| GET | `/releases/{id}/recommendations?...` | recommended settings per objective |
| GET | `/discover/collections?profile=...` | hardware-based collections |
| GET | `/knowledge/index`, `/knowledge/pack/{id}/{v}` | config packs |
| POST | `/contributor/token` | issue a pseudonymous contribution token |
| POST | `/sessions` | submit a session summary |
| GET | `/contributor/sessions` | list own contributions (token auth) |
| DELETE | `/contributor/sessions/{id}` | delete one |
| DELETE | `/contributor` | delete all contributions for the token and revoke it |
| POST | `/knowledge/proposals` | submit a mapping proposal |

Errors: `{ "error": "code", "message": "plain text" }`.

## Submission payload (`POST /sessions`)

```json
{
  "schema": 1,
  "metricsVersion": 1,
  "clientSessionId": "01JF...ULID",
  "release": { "id": "r_8f3k", "gameVersion": "1.04.2" },
  "hardware": {
    "cpu": "AMD Ryzen 7 7800X3D", "cores": 8, "threads": 16,
    "gpu": "NVIDIA GeForce RTX 4070", "gpuDeviceId": "10de:2786", "vramMb": 12282, "laptop": false,
    "ramGb": 32, "ramMhz": 6000, "os": "Windows 11 26200", "driver": "581.15"
  },
  "display": { "width": 2560, "height": 1440, "refresh": 165 },
  "graphics": {
    "api": "dx12", "renderWidth": 1707, "renderHeight": 960,
    "upscaler": "dlss", "upscalerQuality": "quality", "frameGen": "off", "rayTracing": "unknown",
    "preset": "high", "fingerprint": "K7Q2...", "coverage": 0.86,
    "settings": [{ "concept": "shadow_quality", "value": "high", "status": "verified" }]
  },
  "emulator": null,
  "summary": {
    "activeSeconds": 1840, "frames": 171220, "avgFps": 93.1, "medianFps": 94.0,
    "p1LowFps": 71.4, "p01LowFps": 58.9, "stutters": 3,
    "cpuAvg": 41, "gpuAvg": 97, "vramPeakMb": 9800,
    "displayedFps": null, "quality": { "foregroundRatio": 0.98, "heuristicFiltered": false }
  }
}
```

No user name, machine name, path, serial, MAC, board serial, or local
hardware hash. `settings` only when the user allowed "include graphics
settings". Authentication: `Authorization: Bearer <contribution token>`.

## Server validation

- JSON schema (zod or a hand-written validator; one dependency in the Worker
  is acceptable, the desktop rules do not apply to `backend/`, but keep it
  minimal).
- Ranges: `activeSeconds` 300-43,200 (5 min - 12 h); `avgFps` 1-1,000;
  `p1LowFps ≤ medianFps ≤ ~1.5 × avgFps`; `p01 ≤ p1`; `frames ≈ avgFps ×
  activeSeconds` within 10%; `vramPeakMb ≤ vramMb × 1.1`; resolution within
  known sizes; render ≤ output × 2.
- Identity: release ID must exist; hardware names normalised against the
  `hardware_models` table (unknown models accepted into a pending state and
  excluded from aggregates until mapped).
- Duplicate: unique `(token_id, client_session_id)`; plus a content hash of the
  summary to reject the same numbers resubmitted under a new ID.
- Rate: per token 20 submissions/day; per IP (hashed with a daily rotating
  salt, kept 24 h only) 50/day and token issuance 3/day.
- Outliers: a submission is stored but excluded from aggregates when its avgFps
  is outside median ± 3.5 × MAD of its cell (cell = release, gpu model,
  resolution bucket, preset/fingerprint) once the cell has ≥ 8 sessions.
- Influence cap: per token at most 3 sessions per cell count toward an
  aggregate (the most recent 3).

## D1 schema (sketch)

```sql
CREATE TABLE games (id TEXT PRIMARY KEY, title TEXT NOT NULL, igdb_id INTEGER, created_at INTEGER);
CREATE TABLE releases (id TEXT PRIMARY KEY, game_id TEXT NOT NULL REFERENCES games(id), title TEXT,
  platform TEXT NOT NULL, kind TEXT NOT NULL, year INTEGER, pcgw_page TEXT, intended_fps INTEGER);
CREATE TABLE release_ids (provider TEXT, value TEXT, release_id TEXT NOT NULL, PRIMARY KEY (provider, value));
CREATE TABLE game_versions (id INTEGER PRIMARY KEY, release_id TEXT NOT NULL, version TEXT NOT NULL, UNIQUE(release_id, version));

CREATE TABLE hardware_models (id INTEGER PRIMARY KEY, kind TEXT CHECK (kind IN ('cpu','gpu')), vendor TEXT,
  name TEXT NOT NULL, device_id TEXT, laptop INTEGER DEFAULT 0, perf_class INTEGER, score REAL,
  status TEXT DEFAULT 'pending', UNIQUE(kind, name, laptop));
CREATE TABLE hardware_profiles (id INTEGER PRIMARY KEY, cpu_id INTEGER, gpu_id INTEGER, vram_mb INTEGER,
  ram_gb INTEGER, ram_mhz INTEGER, UNIQUE(cpu_id, gpu_id, vram_mb, ram_gb, ram_mhz));
CREATE TABLE settings_profiles (id INTEGER PRIMARY KEY, release_id TEXT, fingerprint TEXT, coverage REAL,
  preset TEXT, upscaler TEXT, upscaler_quality TEXT, frame_gen TEXT, ray_tracing TEXT, api TEXT,
  settings_json TEXT, UNIQUE(release_id, fingerprint, preset, upscaler, upscaler_quality, frame_gen, ray_tracing, api));
CREATE TABLE emulator_versions (id INTEGER PRIMARY KEY, emulator TEXT, version TEXT, UNIQUE(emulator, version));

CREATE TABLE contributors (id INTEGER PRIMARY KEY, token_hash TEXT UNIQUE NOT NULL, created_at INTEGER, revoked_at INTEGER);
CREATE TABLE sessions (id INTEGER PRIMARY KEY, contributor_id INTEGER NOT NULL, client_session_id TEXT NOT NULL,
  content_hash TEXT NOT NULL, release_id TEXT NOT NULL, version_id INTEGER, hw_profile_id INTEGER NOT NULL,
  settings_id INTEGER, emulator_version_id INTEGER, driver TEXT, out_w INTEGER, out_h INTEGER, render_w INTEGER, render_h INTEGER,
  active_s INTEGER, avg_fps REAL, median_fps REAL, p1_fps REAL, p01_fps REAL, displayed_fps REAL, emu_speed REAL,
  stutters INTEGER, cpu_avg REAL, gpu_avg REAL, vram_peak INTEGER, quality_json TEXT,
  status TEXT DEFAULT 'accepted', created_at INTEGER,
  UNIQUE(contributor_id, client_session_id));
CREATE INDEX sessions_cell ON sessions(release_id, hw_profile_id, out_h, settings_id) WHERE status = 'accepted';

CREATE TABLE aggregates (release_id TEXT, gpu_id INTEGER, cpu_class INTEGER, res_bucket INTEGER, settings_id INTEGER,
  n_sessions INTEGER, n_contributors INTEGER, avg_p25 REAL, avg_p50 REAL, avg_p75 REAL, p1_p25 REAL, p1_p50 REAL, p1_p75 REAL,
  newest INTEGER, updated_at INTEGER, PRIMARY KEY (release_id, gpu_id, cpu_class, res_bucket, settings_id));

CREATE TABLE config_packs (id TEXT, version INTEGER, sha256 TEXT, body TEXT, approved_at INTEGER, PRIMARY KEY (id, version));
CREATE TABLE config_proposals (id INTEGER PRIMARY KEY, contributor_id INTEGER, release_id TEXT, body TEXT,
  status TEXT DEFAULT 'pending', created_at INTEGER);
CREATE TABLE schema_versions (version INTEGER PRIMARY KEY, applied_at INTEGER);
```

## Aggregation

- A Cron Trigger every 30 minutes recomputes aggregates only for cells touched
  since the last run (`dirty_cells` table, one row per touched cell, deleted on
  recompute). Each cell's quantiles computed from its accepted sessions with
  the per-contributor cap applied. Bounded per run to stay inside CPU and
  write budgets.
- Predictions and result pages read `aggregates`, never `sessions`, except the
  per-release result browser which pages sessions with `LIMIT 50`.

## Retention and deletion

- Sessions kept 3 years, then deleted; aggregates recomputed.
- Contributor deletion removes their sessions immediately and marks cells dirty.
- Hashed IP rate-limit keys kept 24 h. Cloudflare's own request logs follow
  Cloudflare's policy; Workers Logs / Logpush stay off unless needed for an
  incident, and that is documented in the privacy notice.
- Migrations in `backend/migrations/NNNN_name.sql`, applied by
  `wrangler d1 migrations apply` in CI.
