import { HttpError } from "./http.ts";

export interface SettingValue {
  concept: string;
  value: string;
  status: "verified" | "inferred";
}

export interface SessionPayload {
  clientSessionId: string;
  release: { id: string; gameVersion: string | null };
  hardware: {
    cpu: string; cores: number; threads: number;
    gpu: string; gpuDeviceId: string | null; vramMb: number; laptop: boolean;
    ramGb: number; ramMhz: number; os: string | null; driver: string | null;
  };
  display: { width: number; height: number; refresh: number | null };
  graphics: {
    api: string; renderWidth: number | null; renderHeight: number | null;
    upscaler: string; upscalerQuality: string; frameGen: string; rayTracing: string;
    preset: string; fingerprint: string; coverage: number | null; settings: SettingValue[] | null;
  };
  emulator: { name: string; version: string; speed: number | null } | null;
  summary: {
    activeSeconds: number; frames: number; avgFps: number; medianFps: number;
    p1LowFps: number; p01LowFps: number; stutters: number | null;
    cpuAvg: number | null; gpuAvg: number | null; vramPeakMb: number | null;
    displayedFps: number | null; quality: Record<string, number | boolean> | null;
  };
}

type Bag = Record<string, unknown>;

function bad(field: string, why: string): never {
  throw new HttpError(422, "invalid_session", `${field}: ${why}`);
}

function object(value: unknown, field: string): Bag {
  if (value === null || typeof value !== "object" || Array.isArray(value)) bad(field, "must be an object");
  return value as Bag;
}

function text(bag: Bag, key: string, field: string, max: number, pattern?: RegExp): string {
  const v = bag[key];
  if (typeof v !== "string") bad(`${field}.${key}`, "must be text");
  const s = v.trim();
  if (s.length === 0 || s.length > max) bad(`${field}.${key}`, `must be 1-${max} characters`);
  if (/[\u0000-\u001f\u007f]/.test(s)) bad(`${field}.${key}`, "contains control characters");
  if (pattern && !pattern.test(s)) bad(`${field}.${key}`, "has an unexpected format");
  return s;
}

function optionalText(bag: Bag, key: string, field: string, max: number, pattern?: RegExp): string | null {
  return bag[key] === undefined || bag[key] === null ? null : text(bag, key, field, max, pattern);
}

function word(bag: Bag, key: string, field: string): string {
  const v = bag[key];
  if (v === undefined || v === null) return "";
  if (typeof v !== "string" || !/^[a-z0-9_.+-]{0,24}$/.test(v)) bad(`${field}.${key}`, "must be a short lowercase word");
  return v;
}

function number(bag: Bag, key: string, field: string, min: number, max: number, integer = false): number {
  const v = bag[key];
  if (typeof v !== "number" || !Number.isFinite(v)) bad(`${field}.${key}`, "must be a number");
  if (integer && !Number.isInteger(v)) bad(`${field}.${key}`, "must be a whole number");
  if (v < min || v > max) bad(`${field}.${key}`, `must be between ${min} and ${max}`);
  return v;
}

function optionalNumber(bag: Bag, key: string, field: string, min: number, max: number, integer = false): number | null {
  return bag[key] === undefined || bag[key] === null ? null : number(bag, key, field, min, max, integer);
}

function bool(bag: Bag, key: string, field: string): boolean {
  const v = bag[key];
  if (v === undefined) return false;
  if (typeof v !== "boolean") bad(`${field}.${key}`, "must be true or false");
  return v;
}

const allowed = new Set(["schema", "metricsVersion", "clientSessionId", "release", "hardware", "display", "graphics", "emulator", "summary"]);

export function validateSession(input: unknown): SessionPayload {
  const body = object(input, "body");
  for (const key of Object.keys(body)) if (!allowed.has(key)) bad(key, "is not part of the session format");
  if (body.schema !== 1) bad("schema", "must be 1");
  if (body.metricsVersion !== 1) bad("metricsVersion", "must be 1");
  const clientSessionId = text(body, "clientSessionId", "body", 40, /^[0-9A-Za-z_-]{8,40}$/);

  const r = object(body.release, "release");
  const release = { id: text(r, "id", "release", 24, /^r_[0-9a-z]{6,20}$/), gameVersion: optionalText(r, "gameVersion", "release", 40) };

  const h = object(body.hardware, "hardware");
  const hardware = {
    cpu: text(h, "cpu", "hardware", 80),
    cores: number(h, "cores", "hardware", 1, 256, true),
    threads: number(h, "threads", "hardware", 1, 512, true),
    gpu: text(h, "gpu", "hardware", 80),
    gpuDeviceId: optionalText(h, "gpuDeviceId", "hardware", 9, /^[0-9a-fA-F]{4}:[0-9a-fA-F]{4}$/),
    vramMb: number(h, "vramMb", "hardware", 0, 262144, true),
    laptop: bool(h, "laptop", "hardware"),
    ramGb: number(h, "ramGb", "hardware", 1, 2048, true),
    ramMhz: number(h, "ramMhz", "hardware", 0, 20000, true),
    os: optionalText(h, "os", "hardware", 40),
    driver: optionalText(h, "driver", "hardware", 32),
  };
  if (hardware.threads < hardware.cores) bad("hardware.threads", "must be at least the number of cores");

  const d = object(body.display, "display");
  const display = {
    width: number(d, "width", "display", 640, 15360, true),
    height: number(d, "height", "display", 360, 8640, true),
    refresh: optionalNumber(d, "refresh", "display", 24, 1000, true),
  };

  const g = object(body.graphics, "graphics");
  const graphics = {
    api: word(g, "api", "graphics"),
    renderWidth: optionalNumber(g, "renderWidth", "graphics", 160, 15360 * 2, true),
    renderHeight: optionalNumber(g, "renderHeight", "graphics", 90, 8640 * 2, true),
    upscaler: word(g, "upscaler", "graphics"),
    upscalerQuality: word(g, "upscalerQuality", "graphics"),
    frameGen: word(g, "frameGen", "graphics"),
    rayTracing: word(g, "rayTracing", "graphics"),
    preset: word(g, "preset", "graphics"),
    fingerprint: g.fingerprint === undefined || g.fingerprint === null ? "" : text(g, "fingerprint", "graphics", 64, /^[0-9A-Za-z_-]{4,64}$/),
    coverage: optionalNumber(g, "coverage", "graphics", 0, 1),
    settings: null as SettingValue[] | null,
  };
  if ((graphics.renderWidth === null) !== (graphics.renderHeight === null)) bad("graphics.renderWidth", "needs renderHeight as well");
  if (graphics.renderWidth !== null && (graphics.renderWidth > display.width * 2 || graphics.renderHeight! > display.height * 2))
    bad("graphics.renderWidth", "is more than twice the display size");
  if (g.settings !== undefined && g.settings !== null) {
    if (!Array.isArray(g.settings) || g.settings.length > 80) bad("graphics.settings", "must be a list of at most 80 settings");
    const seen = new Set<string>();
    graphics.settings = g.settings.map((item, i) => {
      const s = object(item, `graphics.settings[${i}]`);
      const concept = text(s, "concept", `graphics.settings[${i}]`, 40, /^[a-z0-9_]+$/);
      if (seen.has(concept)) bad(`graphics.settings[${i}].concept`, "appears twice");
      seen.add(concept);
      const status = text(s, "status", `graphics.settings[${i}]`, 10);
      if (status !== "verified" && status !== "inferred") bad(`graphics.settings[${i}].status`, "must be verified or inferred");
      return { concept, value: text(s, "value", `graphics.settings[${i}]`, 40), status };
    });
  }

  let emulator: SessionPayload["emulator"] = null;
  if (body.emulator !== undefined && body.emulator !== null) {
    const e = object(body.emulator, "emulator");
    emulator = {
      name: text(e, "name", "emulator", 24, /^[a-z0-9_-]+$/),
      version: text(e, "version", "emulator", 40),
      speed: optionalNumber(e, "speed", "emulator", 0, 10),
    };
  }

  const s = object(body.summary, "summary");
  const summary = {
    activeSeconds: number(s, "activeSeconds", "summary", 300, 43200, true),
    frames: number(s, "frames", "summary", 1, 1000 * 43200, true),
    avgFps: number(s, "avgFps", "summary", 1, 1000),
    medianFps: number(s, "medianFps", "summary", 1, 1500),
    p1LowFps: number(s, "p1LowFps", "summary", 0, 1000),
    p01LowFps: number(s, "p01LowFps", "summary", 0, 1000),
    stutters: optionalNumber(s, "stutters", "summary", 0, 1_000_000, true),
    cpuAvg: optionalNumber(s, "cpuAvg", "summary", 0, 100),
    gpuAvg: optionalNumber(s, "gpuAvg", "summary", 0, 100),
    vramPeakMb: optionalNumber(s, "vramPeakMb", "summary", 0, 262144, true),
    displayedFps: optionalNumber(s, "displayedFps", "summary", 1, 2000),
    quality: null as Record<string, number | boolean> | null,
  };
  if (summary.p1LowFps > summary.medianFps) bad("summary.p1LowFps", "is above the median");
  if (summary.p01LowFps > summary.p1LowFps) bad("summary.p01LowFps", "is above the 1% low");
  if (summary.medianFps > summary.avgFps * 1.5) bad("summary.medianFps", "is more than 1.5 times the average");
  const expected = summary.avgFps * summary.activeSeconds;
  if (Math.abs(summary.frames - expected) > expected * 0.1) bad("summary.frames", "does not match the average frame rate over the active time");
  if (summary.vramPeakMb !== null && hardware.vramMb > 0 && summary.vramPeakMb > hardware.vramMb * 1.1) bad("summary.vramPeakMb", "is above the card's video memory");
  if (s.quality !== undefined && s.quality !== null) {
    const q = object(s.quality, "summary.quality");
    const keys = Object.keys(q);
    if (keys.length > 8) bad("summary.quality", "has too many fields");
    const out: Record<string, number | boolean> = {};
    for (const key of keys) {
      if (!/^[A-Za-z]{1,24}$/.test(key)) bad("summary.quality", "has an unexpected field name");
      const v = q[key];
      if (typeof v !== "boolean" && !(typeof v === "number" && Number.isFinite(v))) bad(`summary.quality.${key}`, "must be a number or true/false");
      out[key] = v as number | boolean;
    }
    summary.quality = out;
  }
  return { clientSessionId, release, hardware, display, graphics, emulator, summary };
}
