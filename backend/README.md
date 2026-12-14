# Zerk Sense 5 community server

A Cloudflare Worker with a D1 database. It takes opt-in performance sessions from Zerk Sense 5 and combines them into per-game results for similar hardware. The design is in [docs/game-hub/08-community-backend.md](../docs/game-hub/08-community-backend.md) and the privacy rules in [09-privacy.md](../docs/game-hub/09-privacy.md).

## Run it locally

Needs Node 22.18 or later. No Cloudflare account is needed for local work.

```
npm install
npm run migrate:local
npm run dev
```

The Worker listens on `http://localhost:8787`. `npm run dev -- --test-scheduled` adds `/__scheduled?cron=*/30+*+*+*+*` to run the aggregation by hand.

```
npm test
npm run check
```

`npm test` runs the Worker against an in-memory SQLite database (`node:sqlite`) with the real migrations. `npm run check` type-checks it.

## Deploy

1. Create the database: `npx wrangler d1 create zerksense5`, and put the `database_id` it prints into `wrangler.jsonc`.
2. Set the rate-limit secret: `npx wrangler secret put RATE_SECRET` (any long random string).
   For Store prices also set the GG.deals API key: `npx wrangler secret put GGDEALS_KEY`. Without it `/v1/prices` serves only what is already cached.
3. `npm run migrate:remote`, then `npm run deploy`.

## API

Every request except `/v1/health` needs `X-ZS5-Schema: 1`; anything else gets `426`. Errors are `{ "error": "code", "message": "text" }`.

| Method | Path | Auth | Purpose |
| --- | --- | --- | --- |
| GET | `/v1/health` | | Server is up and its schema version |
| POST | `/v1/contributor/token` | | New contribution token (3 per IP per day) |
| POST | `/v1/releases/resolve` | | Map store and wiki ids to release ids; creates a release when a title is given |
| POST | `/v1/sessions` | token | Send one session summary |
| GET | `/v1/contributor/sessions?before=` | token | Your sessions, 50 per page |
| DELETE | `/v1/contributor/sessions/{id}` | token | Delete one of your sessions |
| DELETE | `/v1/contributor` | token | Delete all your sessions and revoke the token |
| GET | `/v1/prices?region=eu&steam=420,730` | | GG.deals lowest prices for up to 100 Steam app ids |

Release ids: `steam`, `gog` (numbers), `epic`, `pcgw` (page title), `serial` (disc serial such as `BLUS-30179`), `rom` (`platform:sha1`).

## Limits

| Limit | Value |
| --- | --- |
| Sessions per token | 20 per day |
| Sessions per IP | 50 per day |
| Tokens per IP | 3 per day |
| New releases per IP | 200 per day |
| All sessions | `DAILY_SESSION_BUDGET` per day (6000), then `503` with `Retry-After` |
| Body | 32 KB |
| GG.deals ids fetched per IP | 600 per day; past that only cached prices are served |

IP addresses are never stored. Rate limits use an HMAC of the IP with a key that changes every day; those rows are deleted the next day.

## Prices

`/v1/prices` answers from the `prices` table and asks GG.deals (`api.gg.deals/v1/prices/by-steam-app-id/`) only for ids it has never seen or whose row is older than an hour (a day for ids GG.deals does not list), in one request of up to 100 ids. GG.deals allows 100 ids a minute and 1000 an hour per key: the `x-ratelimit-remaining` and `x-ratelimit-reset` headers are kept in `ggdeals_budget`, a fetch never asks for more than remains, and after a 429 nothing is fetched until the reset. Old rows are served while GG.deals cannot be asked; ids with no row at all are listed in `pending`. The key is never sent to clients, and clients send only Steam ids and a region.

Answer: `{ "region": "eu", "source": "GG.deals", "prices": { "420": { "title", "url", "currentRetail", "currentKeyshops", "historicalRetail", "historicalKeyshops", "currency", "fetchedAt" }, "1": null }, "pending": [730] }`. Prices are decimal strings or null; `url` is always a `https://gg.deals/` page.

## Scheduled jobs

- Every 30 minutes: recompute results for up to 100 changed cells. A cell is one release, GPU model, CPU model, resolution bucket and settings profile. Within a cell, sessions more than 3.5 modified z-scores from the median are marked as outliers once the cell has 8 sessions, and only the latest 3 sessions per token count.
- Daily at 03:17 UTC: delete sessions older than 3 years, prices not refreshed for 30 days and yesterday's rate-limit rows, and move pending sessions whose hardware has since been accepted or rejected.

## Hardware moderation

GPUs from NVIDIA, AMD and Intel and the usual CPU families are accepted automatically. Anything else is stored as `pending` and its sessions are left out of results until it is reviewed:

```
npx wrangler d1 execute zerksense5 --remote --command "SELECT id, kind, name FROM hardware_models WHERE status = 'pending'"
npx wrangler d1 execute zerksense5 --remote --command "UPDATE hardware_models SET status = 'accepted' WHERE id = 42"
```

Use `rejected` instead to drop a model's pending sessions at the next daily run.
