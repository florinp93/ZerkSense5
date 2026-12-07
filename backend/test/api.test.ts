import { test } from "node:test";
import assert from "node:assert/strict";
import { fileURLToPath } from "node:url";
import worker from "../src/index.ts";
import { aggregate, capPerContributor, housekeeping, outliers, quantile } from "../src/aggregate.ts";
import { classify, cpuClass, cpuKey, gpuClass, gpuKey } from "../src/classes.ts";
import { cleanName, gpuName, resBucket } from "../src/hardware.ts";
import { TestD1 } from "./d1.ts";

const migrations = fileURLToPath(new URL("../migrations", import.meta.url));

function setup() {
  const db = new TestD1(migrations);
  const env = { DB: db as unknown as D1Database, RATE_SECRET: "test", DAILY_SESSION_BUDGET: "6000" };
  let ip = 1;
  const call = async (method: string, path: string, body?: unknown, token?: string, headers: Record<string, string> = {}) => {
    const response = await worker.fetch(new Request(`https://api.test${path}`, {
      method,
      headers: {
        "x-zs5-schema": "1",
        "cf-connecting-ip": headers["cf-connecting-ip"] ?? `10.0.0.${ip}`,
        ...(body === undefined ? {} : { "content-type": "application/json" }),
        ...(token ? { authorization: `Bearer ${token}` } : {}),
        ...headers,
      },
      body: body === undefined ? undefined : JSON.stringify(body),
    }), env);
    const text = await response.text();
    return { status: response.status, body: text ? JSON.parse(text) : null, headers: response.headers };
  };
  const nextIp = () => ip++;
  return { db, env, call, nextIp };
}

function session(release: string, id: string, overrides: { avg?: number; gpu?: string; cpu?: string; width?: number; height?: number } = {}) {
  const avg = overrides.avg ?? 90;
  return {
    schema: 1,
    metricsVersion: 1,
    clientSessionId: id,
    release: { id: release, gameVersion: "1.0.4" },
    hardware: {
      cpu: overrides.cpu ?? "AMD Ryzen 7 7800X3D 8-Core Processor", cores: 8, threads: 16,
      gpu: overrides.gpu ?? "NVIDIA GeForce RTX 4070", gpuDeviceId: "10de:2786", vramMb: 12282, laptop: false,
      ramGb: 32, ramMhz: 6000, os: "Windows 11 26200", driver: "581.15",
    },
    display: { width: overrides.width ?? 2560, height: overrides.height ?? 1440, refresh: 165 },
    graphics: {
      api: "dx12", renderWidth: 1707, renderHeight: 960, upscaler: "dlss", upscalerQuality: "quality",
      frameGen: "off", rayTracing: "off", preset: "high", coverage: 0.9,
      settings: [{ concept: "shadow_quality", value: "High", status: "verified" }, { concept: "texture_quality", value: "Ultra", status: "verified" }],
    },
    emulator: null,
    summary: {
      activeSeconds: 1800, frames: Math.round(avg * 1800), avgFps: avg, medianFps: avg + 1, p1LowFps: avg * 0.75, p01LowFps: avg * 0.6,
      stutters: 2, cpuAvg: 40, gpuAvg: 97, vramPeakMb: 9800, displayedFps: null, quality: { foregroundRatio: 0.98, heuristicFiltered: false },
    },
  };
}

async function release(call: ReturnType<typeof setup>["call"], title = "Test Game", steam = "123456") {
  const r = await call("POST", "/v1/releases/resolve", { items: [{ ids: { steam }, title }] });
  assert.equal(r.status, 200);
  return r.body.results[0].release as string;
}

test("health needs no schema header, other routes do", async () => {
  const { call } = setup();
  const health = await call("GET", "/v1/health", undefined, undefined, { "x-zs5-schema": "" });
  assert.equal(health.status, 200);
  const old = await call("POST", "/v1/contributor/token", undefined, undefined, { "x-zs5-schema": "0" });
  assert.equal(old.status, 426);
});

test("tokens are random, stored hashed and limited per IP", async () => {
  const { call, db } = setup();
  const a = await call("POST", "/v1/contributor/token", undefined, undefined, { "cf-connecting-ip": "1.1.1.1" });
  const b = await call("POST", "/v1/contributor/token", undefined, undefined, { "cf-connecting-ip": "1.1.1.1" });
  assert.equal(a.status, 201);
  assert.match(a.body.token, /^zs5_[A-Za-z0-9_-]{43}$/);
  assert.notEqual(a.body.token, b.body.token);
  const stored = db.db.prepare("SELECT token_hash FROM contributors").all() as { token_hash: string }[];
  assert.ok(stored.every((r) => r.token_hash.length === 64 && !r.token_hash.includes(a.body.token)));
  await call("POST", "/v1/contributor/token", undefined, undefined, { "cf-connecting-ip": "1.1.1.1" });
  const fourth = await call("POST", "/v1/contributor/token", undefined, undefined, { "cf-connecting-ip": "1.1.1.1" });
  assert.equal(fourth.status, 429);
  assert.ok(Number(fourth.headers.get("retry-after")) > 0);
  const keys = db.db.prepare("SELECT key FROM rate_limits").all() as { key: string }[];
  assert.ok(keys.every((k) => !k.key.includes("1.1.1.1")));
});

test("resolve creates a release once and links more ids to it", async () => {
  const { call } = setup();
  const first = await release(call, "Red Dead Redemption 2", "1174180");
  assert.match(first, /^r_[0-9a-z]{10}$/);
  const again = await call("POST", "/v1/releases/resolve", { items: [{ ids: { steam: "1174180", pcgw: "Red Dead Redemption 2" } }] });
  assert.equal(again.body.results[0].release, first);
  const byPage = await call("POST", "/v1/releases/resolve", { items: [{ ids: { pcgw: "Red Dead Redemption 2" } }] });
  assert.equal(byPage.body.results[0].release, first);
  const unknown = await call("POST", "/v1/releases/resolve", { items: [{ ids: { steam: "999" } }] });
  assert.equal(unknown.body.results[0].release, null);
  const bad = await call("POST", "/v1/releases/resolve", { items: [{ ids: { steam: "abc" }, title: "x" }] });
  assert.equal(bad.status, 422);
});

test("a valid session is stored, aggregated and listed; duplicates are caught", async () => {
  const { call, db, env } = setup();
  const r = await release(call);
  const token = (await call("POST", "/v1/contributor/token")).body.token;
  const sent = await call("POST", "/v1/sessions", session(r, "01JFSESSION0001"), token);
  assert.equal(sent.status, 201, JSON.stringify(sent.body));
  assert.equal(sent.body.status, "accepted");
  const again = await call("POST", "/v1/sessions", session(r, "01JFSESSION0001"), token);
  assert.equal(again.status, 200);
  assert.equal(again.body.duplicate, true);
  const copy = await call("POST", "/v1/sessions", session(r, "01JFSESSION0002"), token);
  assert.equal(copy.status, 409);

  assert.equal(await aggregate(env), 1);
  const agg = db.db.prepare("SELECT * FROM aggregates").get() as Record<string, number>;
  assert.equal(agg.n_sessions, 1);
  assert.equal(agg.avg_p50, 90);
  assert.equal(agg.res_bucket, 1440);
  const gpu = db.db.prepare("SELECT name, vendor, status FROM hardware_models WHERE kind = 'gpu'").get() as Record<string, string>;
  assert.deepEqual({ ...gpu }, { name: "GeForce RTX 4070", vendor: "nvidia", status: "accepted" });
  const cpu = db.db.prepare("SELECT name FROM hardware_models WHERE kind = 'cpu'").get() as Record<string, string>;
  assert.equal(cpu.name, "AMD Ryzen 7 7800X3D");

  const list = await call("GET", "/v1/contributor/sessions", undefined, token);
  assert.equal(list.status, 200);
  assert.equal(list.body.sessions.length, 1);
  assert.equal(list.body.sessions[0].release.title, "Test Game");
  assert.match(list.body.sessions[0].month, /^\d{4}-\d{2}$/);
});

test("invalid numbers and unknown fields are rejected", async () => {
  const { call } = setup();
  const r = await release(call);
  const token = (await call("POST", "/v1/contributor/token")).body.token;
  const cases: [string, (s: ReturnType<typeof session>) => void][] = [
    ["too short", (s) => { s.summary.activeSeconds = 120; s.summary.frames = 120 * 90; }],
    ["frames off", (s) => { s.summary.frames = 10; }],
    ["1% low above median", (s) => { s.summary.p1LowFps = 200; }],
    ["vram above card", (s) => { s.summary.vramPeakMb = 20000; }],
    ["render too large", (s) => { s.graphics.renderWidth = 9000; }],
    ["extra field", (s) => { (s as Record<string, unknown>).userName = "me"; }],
    ["unknown release", (s) => { s.release.id = "r_unknown00"; }],
    ["emulator on a PC release", (s) => { (s as Record<string, unknown>).emulator = { name: "rpcs3", version: "0.0.38" }; }],
  ];
  let n = 10;
  for (const [name, change] of cases) {
    const s = session(r, `01JFBAD${n++}XXXX`);
    change(s);
    const res = await call("POST", "/v1/sessions", s, token);
    assert.equal(res.status, 422, `${name}: ${JSON.stringify(res.body)}`);
  }
  const noToken = await call("POST", "/v1/sessions", session(r, "01JFNOTOKEN01"));
  assert.equal(noToken.status, 401);
});

test("unknown hardware waits as pending and joins once the model is accepted", async () => {
  const { call, db, env } = setup();
  const r = await release(call);
  const token = (await call("POST", "/v1/contributor/token")).body.token;
  const sent = await call("POST", "/v1/sessions", session(r, "01JFPENDING01", { gpu: "Microsoft Basic Render Driver" }), token);
  assert.equal(sent.body.status, "pending");
  await aggregate(env);
  assert.equal((db.db.prepare("SELECT COUNT(*) AS n FROM aggregates").get() as { n: number }).n, 0);
  db.db.exec("UPDATE hardware_models SET status = 'accepted' WHERE kind = 'gpu'");
  await housekeeping(env);
  await aggregate(env);
  assert.equal((db.db.prepare("SELECT COUNT(*) AS n FROM aggregates").get() as { n: number }).n, 1);
});

test("per-token daily limit and the global budget", async () => {
  const { call, env } = setup();
  const r = await release(call);
  const token = (await call("POST", "/v1/contributor/token")).body.token;
  for (let i = 0; i < 20; i++) {
    const res = await call("POST", "/v1/sessions", session(r, `01JFLIMIT${String(i).padStart(4, "0")}`, { avg: 60 + i }), token);
    assert.equal(res.status, 201);
  }
  const over = await call("POST", "/v1/sessions", session(r, "01JFLIMIT9999", { avg: 99 }), token);
  assert.equal(over.status, 429);
  env.DAILY_SESSION_BUDGET = "20";
  const other = (await call("POST", "/v1/contributor/token")).body.token;
  const full = await call("POST", "/v1/sessions", session(r, "01JFBUDGET001", { avg: 98 }), other);
  assert.equal(full.status, 503);
  assert.ok(Number(full.headers.get("retry-after")) > 0);
});

test("deleting a session or the contributor removes data and updates aggregates", async () => {
  const { call, db, env } = setup();
  const r = await release(call);
  const a = (await call("POST", "/v1/contributor/token")).body.token;
  const b = (await call("POST", "/v1/contributor/token")).body.token;
  const one = await call("POST", "/v1/sessions", session(r, "01JFDELETE001", { avg: 80 }), a);
  await call("POST", "/v1/sessions", session(r, "01JFDELETE002", { avg: 82 }), a);
  await call("POST", "/v1/sessions", session(r, "01JFDELETE003", { avg: 100 }), b);
  await aggregate(env);
  assert.equal((db.db.prepare("SELECT n_sessions FROM aggregates").get() as { n_sessions: number }).n_sessions, 3);

  const notMine = await call("DELETE", `/v1/contributor/sessions/${one.body.id}`, undefined, b);
  assert.equal(notMine.status, 404);
  assert.equal((await call("DELETE", `/v1/contributor/sessions/${one.body.id}`, undefined, a)).status, 204);
  await aggregate(env);
  assert.equal((db.db.prepare("SELECT n_sessions FROM aggregates").get() as { n_sessions: number }).n_sessions, 2);

  assert.equal((await call("DELETE", "/v1/contributor", undefined, a)).status, 204);
  await aggregate(env);
  const left = db.db.prepare("SELECT n_sessions, n_contributors, avg_p50 FROM aggregates").get() as Record<string, number>;
  assert.deepEqual({ ...left }, { n_sessions: 1, n_contributors: 1, avg_p50: 100 });
  assert.equal((await call("GET", "/v1/contributor/sessions", undefined, a)).status, 401);

  assert.equal((await call("DELETE", "/v1/contributor", undefined, b)).status, 204);
  await aggregate(env);
  assert.equal((db.db.prepare("SELECT COUNT(*) AS n FROM aggregates").get() as { n: number }).n, 0);
});

test("sessions are bucketed by resolution and settings", async () => {
  const { call, db, env } = setup();
  const r = await release(call);
  const token = (await call("POST", "/v1/contributor/token")).body.token;
  await call("POST", "/v1/sessions", session(r, "01JFBUCKET001", { avg: 90 }), token);
  await call("POST", "/v1/sessions", session(r, "01JFBUCKET002", { avg: 70, width: 3440, height: 1440 }), token);
  const fourK = session(r, "01JFBUCKET003", { avg: 50, width: 3840, height: 2160 });
  fourK.graphics.renderWidth = 2560;
  fourK.graphics.renderHeight = 1440;
  await call("POST", "/v1/sessions", fourK, token);
  const ultra = session(r, "01JFBUCKET004", { avg: 75 });
  ultra.graphics.settings[0].value = "Ultra";
  await call("POST", "/v1/sessions", ultra, token);
  await aggregate(env);
  const cells = db.db.prepare("SELECT res_bucket, settings_id, avg_p50 FROM aggregates ORDER BY res_bucket, settings_id").all() as Record<string, number>[];
  assert.deepEqual(cells.map((c) => [c.res_bucket, c.avg_p50]), [[1440, 90], [1440, 75], [1441, 70], [2160, 50]]);
  assert.notEqual(cells[0].settings_id, cells[1].settings_id);
});

test("statistics helpers", () => {
  assert.equal(quantile([10, 20, 30, 40], 0.5), 25);
  assert.equal(quantile([5], 0.75), 5);
  const rows = [80, 81, 82, 83, 84, 85, 86, 87, 400].map((avg_fps, id) => ({ id, avg_fps }));
  assert.deepEqual([...outliers(rows)], [8]);
  assert.equal(outliers(rows.slice(0, 7).concat([{ id: 99, avg_fps: 999 }]).slice(0, 7)).size, 0);
  const capped = capPerContributor([1, 2, 3, 4, 5].map((t) => ({ contributor_id: 1, created_at: t })).concat([{ contributor_id: 2, created_at: 1 }]));
  assert.deepEqual(capped.map((r) => [r.contributor_id, r.created_at]), [[1, 5], [1, 4], [1, 3], [2, 1]]);
  assert.equal(resBucket(1920, 1080), 1080);
  assert.equal(resBucket(3440, 1440), 1441);
  assert.equal(resBucket(2560, 1600), 0);
  assert.equal(cleanName("Intel(R) Core(TM) i7-10700K CPU @ 3.80GHz"), "Intel Core i7-10700K");
  assert.equal(gpuName("NVIDIA GeForce RTX 4060 Laptop GPU"), "GeForce RTX 4060");
});

test("outliers are kept but left out of the aggregate", async () => {
  const { call, db, env } = setup();
  const r = await release(call);
  const fps = [87, 88, 89, 90, 91, 92, 93, 94, 400];
  for (let i = 0; i < fps.length; i++) {
    const token = (await call("POST", "/v1/contributor/token", undefined, undefined, { "cf-connecting-ip": `10.1.0.${i}` })).body.token;
    const s = session(r, `01JFOUTLIER${i}00`, { avg: fps[i] });
    s.summary.medianFps = fps[i];
    s.summary.p1LowFps = fps[i] * 0.7;
    s.summary.p01LowFps = fps[i] * 0.5;
    const res = await call("POST", "/v1/sessions", s, token, { "cf-connecting-ip": `10.1.0.${i}` });
    assert.equal(res.status, 201, JSON.stringify(res.body));
  }
  await aggregate(env);
  const agg = db.db.prepare("SELECT n_sessions, avg_p50 FROM aggregates").get() as Record<string, number>;
  assert.deepEqual({ ...agg }, { n_sessions: 8, avg_p50: 90.5 });
  assert.equal((db.db.prepare("SELECT COUNT(*) AS n FROM sessions WHERE status = 'outlier'").get() as { n: number }).n, 1);
});

test("predictions follow the ladder and never show numbers below the minimums", async () => {
  const { call, nextIp } = setup();
  const game = await release(call, "Ladder Game", "777001");
  const query = "/v1/predictions?gpu=NVIDIA%20GeForce%20RTX%204070&cpu=AMD%20Ryzen%207%207800X3D%208-Core%20Processor&w=2560&h=1440";
  let n = 0;
  const send = async (count: number, cpu?: string) => {
    for (let k = 0; k < count; k++) {
      const i = n++;
      nextIp();
      const token = (await call("POST", "/v1/contributor/token")).body.token;
      for (let j = 0; j < 2; j++) {
        const r = await call("POST", "/v1/sessions", session(game, `ladder${cpu ? "c" : "a"}${i}x${j}`, { avg: 80 + i * 3 + j, cpu }), token);
        assert.equal(r.status, 201);
      }
    }
  };
  const empty = await call("GET", query);
  assert.equal(empty.status, 200);
  assert.deepEqual(empty.body.releases, []);

  await send(2);
  assert.deepEqual((await call("GET", query)).body.releases, [], "4 sessions from 2 players is below every minimum");

  await send(1);
  const tier1 = (await call("GET", query)).body.releases[0];
  assert.equal(tier1.tier, 1);
  assert.equal(tier1.label, "Measured on matching hardware");
  assert.equal(tier1.sessions, 6);
  assert.equal(tier1.contributors, 3);
  assert.deepEqual(tier1.ids, { steam: ["777001"] });
  assert.ok(tier1.fps.p25 <= tier1.fps.p50 && tier1.fps.p50 <= tier1.fps.p75);
  assert.equal(tier1.settings.preset, "high");

  const otherCpu = "/v1/predictions?gpu=NVIDIA%20GeForce%20RTX%204070&cpu=Intel%20Core%20i9-13900K&w=2560&h=1440";
  await call("POST", "/v1/sessions", session(game, "seedintel01", { avg: 70, cpu: "Intel Core i9-13900K" }), (await (async () => { nextIp(); return (await call("POST", "/v1/contributor/token")).body.token; })()));
  await send(1, "Intel Core i9-13900K");
  const tier2 = (await call("GET", otherCpu)).body.releases[0];
  assert.equal(tier2.tier, 2);
  assert.equal(tier2.label, "Measured on the same GPU");
  assert.ok(tier2.sessions >= 8 && tier2.contributors >= 4);

  const similar = "/v1/predictions?gpu=NVIDIA%20GeForce%20RTX%203080&cpu=Intel%20Core%20i9-13900K&w=2560&h=1440";
  assert.deepEqual((await call("GET", similar)).body.releases, [], "a similar GPU needs 12 sessions from 5 players");
  await send(2);
  const tier3 = (await call("GET", similar)).body.releases[0];
  assert.equal(tier3.tier, 3);
  assert.equal(tier3.label, "Estimated from similar hardware");
  assert.ok(tier3.sessions >= 12 && tier3.contributors >= 5);
  assert.deepEqual((await call("GET", similar.replace("RTX%203080", "RTX%204090"))).body.releases, [], "a much faster GPU is not similar");

  assert.deepEqual((await call("GET", query.replace("w=2560&h=1440", "w=1920&h=1080"))).body.releases, [], "another resolution has no data");
  assert.deepEqual((await call("GET", query + "&fg=1")).body.releases, [], "frame generation requests never use non-FG sessions");
  assert.equal((await call("GET", "/v1/predictions?gpu=&w=2560&h=1440")).status, 422);
});

test("hardware classes are rough spec estimates grouped in 12% steps", async () => {
  assert.equal(gpuKey(gpuName("NVIDIA GeForce RTX 4070 Ti SUPER")), "rtx4070tisuper");
  assert.equal(gpuKey(gpuName("AMD Radeon RX 7900 XTX")), "rx7900xtx");
  assert.equal(gpuKey(gpuName("Intel(R) Arc(TM) A770 Graphics")), "arca770");
  assert.equal(cpuKey(cleanName("13th Gen Intel(R) Core(TM) i5-13600KF")), "i5-13600k");
  assert.equal(cpuKey(cleanName("Intel(R) Core(TM) i5-12400F")), "i5-12400");
  assert.equal(cpuKey(cleanName("AMD Ryzen 7 7800X3D 8-Core Processor")), "r7800x3d");
  assert.equal(cpuKey(cleanName("AMD Ryzen 5 5600XT 6-Core Processor")), "r5600x");
  assert.equal(cpuKey("Intel(R) Core(TM) Ultra 7 265KF"), "u7-265k");
  const g = (name: string) => gpuClass(name, false)!.perfClass;
  const c = (name: string) => cpuClass(name)!.perfClass;
  assert.ok(g("GeForce GTX 1060 6GB") < g("GeForce RTX 3060") && g("GeForce RTX 3060") < g("GeForce RTX 4070") && g("GeForce RTX 4070") < g("GeForce RTX 4090"));
  assert.ok(Math.abs(g("GeForce RTX 4070") - g("GeForce RTX 3080")) <= 1);
  assert.ok(Math.abs(g("Radeon RX 6800 XT") - g("GeForce RTX 3080")) <= 1);
  assert.ok(Math.abs(g("Radeon RX 7800 XT") - g("GeForce RTX 4070")) <= 1);
  assert.ok(Math.abs(c("AMD Ryzen 7 7800X3D") - c("Intel Core i9-13900K")) <= 1);
  assert.ok(c("AMD Ryzen 5 3600") < c("AMD Ryzen 7 5800X3D"));
  assert.equal(gpuClass("GeForce RTX 4070", true), null, "laptop GPUs have no class until power limits are known");
  assert.equal(gpuClass("GeForce RTX 9999", false), null);
  assert.equal(cpuClass("Some Unknown CPU"), null);

  const { env } = setup();
  await env.DB.prepare("INSERT INTO hardware_models (kind, vendor, name, laptop, status) VALUES ('gpu', 'nvidia', 'GeForce RTX 4070', 0, 'accepted'), ('cpu', 'intel', 'Mystery CPU', 0, 'accepted')").run();
  assert.equal(await classify(env.DB), 1);
  const rows = (await env.DB.prepare("SELECT name, perf_class FROM hardware_models ORDER BY name").all<{ name: string; perf_class: number | null }>()).results;
  assert.deepEqual(rows.map((r) => [r.name, r.perf_class]), [["GeForce RTX 4070", g("GeForce RTX 4070")], ["Mystery CPU", null]]);
  assert.equal(await classify(env.DB), 0, "unchanged classes are not written again");
});

test("ports get their own release and never take over the official game", async () => {
  const { call, env, nextIp } = setup();
  const resolve = async (ids: Record<string, string>, title?: string) => call("POST", "/v1/releases/resolve", { items: [{ ids, title }] });
  const port = (await resolve({ port: "Grand Theft Auto VI" }, "Grand Theft Auto VI (PC port)")).body.results[0];
  assert.match(port.release, /^r_/);
  assert.equal(port.title, "Grand Theft Auto VI (PC port)");
  const stored = await env.DB.prepare("SELECT kind, port FROM releases WHERE id = ?1").bind(port.release).first<{ kind: string; port: number }>();
  assert.deepEqual([stored?.kind, stored?.port], ["native", 1]);
  assert.equal((await resolve({ port: "Grand Theft Auto VI" })).body.results[0].release, port.release);
  assert.equal((await resolve({ port: "Grand Theft Auto VI", pcgw: "Grand Theft Auto VI" }, "x")).status, 422);

  await env.DB.prepare("INSERT INTO release_ids (provider, value, release_id) VALUES ('pcgw', 'Grand Theft Auto VI', ?1)").bind(port.release).run();
  assert.equal((await resolve({ pcgw: "Grand Theft Auto VI" })).body.results[0].release, port.release, "older apps that only know the page land on the port");
  const official = (await resolve({ steam: "3240220", pcgw: "Grand Theft Auto VI" }, "Grand Theft Auto VI")).body.results[0].release;
  assert.notEqual(official, port.release, "a store copy gets the official release");
  assert.equal((await resolve({ steam: "3240220" })).body.results[0].release, official);

  nextIp();
  const token = (await call("POST", "/v1/contributor/token")).body.token;
  const sent = await call("POST", "/v1/sessions", session(port.release, "portsession01"), token);
  assert.equal(sent.status, 201);
});
