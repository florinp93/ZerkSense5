import { modelClass } from "./classes.ts";

const vendors: Record<string, string> = { "10de": "nvidia", "1002": "amd", "1022": "amd", "8086": "intel", "5143": "qualcomm" };

export function cleanName(name: string): string {
  return name
    .replace(/\((R|TM|C)\)|[®™©]/gi, " ")
    .replace(/\s+CPU\s+@.*$/i, "")
    .replace(/\s+@\s*[\d.]+\s*GHz.*$/i, "")
    .replace(/\s+\d+-Core Processor$/i, "")
    .replace(/\s+(Processor|Graphics Adapter)$/i, "")
    .replace(/\s+w\/\s+Radeon.*$/i, "")
    .replace(/\s+with Radeon Graphics$/i, "")
    .replace(/\s+/g, " ")
    .trim();
}

export function gpuName(name: string): string {
  return cleanName(name).replace(/^(NVIDIA|AMD|ATI|Intel)\s+/i, "").replace(/\s+Laptop GPU$/i, "").trim();
}

export function gpuVendor(deviceId: string | undefined, name: string): string | null {
  const vendor = deviceId ? vendors[deviceId.slice(0, 4).toLowerCase()] : undefined;
  if (vendor) return vendor;
  if (/geforce|quadro|nvidia|rtx|gtx/i.test(name)) return "nvidia";
  if (/radeon|amd/i.test(name)) return "amd";
  if (/intel|\barc\b|iris|uhd/i.test(name)) return "intel";
  return null;
}

export function cpuVendor(name: string): string | null {
  if (/\bintel\b|\bcore\b|xeon|pentium|celeron/i.test(name)) return "intel";
  if (/\bamd\b|ryzen|threadripper|athlon|epyc/i.test(name)) return "amd";
  if (/snapdragon|qualcomm/i.test(name)) return "qualcomm";
  return null;
}

export function gpuLooksReal(name: string, vendor: string | null): boolean {
  if (!vendor) return false;
  if (/basic (display|render)|microsoft|virtual|remote|parsec|meta|citrix|vmware/i.test(name)) return false;
  return /geforce|rtx|gtx|quadro|titan|radeon|\barc\b|iris|uhd|adreno/i.test(name);
}

export function cpuLooksReal(name: string, vendor: string | null): boolean {
  return vendor !== null && /core|ryzen|xeon|threadripper|athlon|pentium|celeron|snapdragon|epyc|\bi[3579]-|ultra/i.test(name);
}

export const RES = { other: 0, p720: 720, p900: 900, p1080: 1080, p1440: 1440, p2160: 2160, uw1080: 1081, uw1440: 1441, uw2160: 2161 };

export function resBucket(width: number, height: number): number {
  const ultrawide = width / height >= 2.2;
  const near = (target: number) => Math.abs(height - target) <= target * 0.06;
  if (near(1440)) return ultrawide ? RES.uw1440 : RES.p1440;
  if (near(1080)) return ultrawide ? RES.uw1080 : RES.p1080;
  if (near(2160)) return ultrawide ? RES.uw2160 : RES.p2160;
  if (ultrawide) return RES.other;
  if (near(720)) return RES.p720;
  if (near(900)) return RES.p900;
  return RES.other;
}

export async function modelId(db: D1Database, kind: "cpu" | "gpu", name: string, vendor: string | null, deviceId: string | null, laptop: boolean, accepted: boolean): Promise<{ id: number; status: string }> {
  const existing = await db.prepare("SELECT id, status FROM hardware_models WHERE kind = ?1 AND name = ?2 AND laptop = ?3")
    .bind(kind, name, laptop ? 1 : 0).first<{ id: number; status: string }>();
  if (existing) return existing;
  const c = modelClass(kind, name, laptop);
  const created = await db.prepare(
    "INSERT INTO hardware_models (kind, vendor, name, device_id, laptop, status, score, perf_class) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8) ON CONFLICT DO NOTHING RETURNING id, status",
  ).bind(kind, vendor, name, deviceId, laptop ? 1 : 0, accepted ? "accepted" : "pending", c?.score ?? null, c?.perfClass ?? null).first<{ id: number; status: string }>();
  if (created) return created;
  return (await db.prepare("SELECT id, status FROM hardware_models WHERE kind = ?1 AND name = ?2 AND laptop = ?3")
    .bind(kind, name, laptop ? 1 : 0).first<{ id: number; status: string }>())!;
}

export async function profileId(db: D1Database, cpu: number, gpu: number, vramMb: number, ramGb: number, ramMhz: number): Promise<number> {
  const select = db.prepare("SELECT id FROM hardware_profiles WHERE cpu_id = ?1 AND gpu_id = ?2 AND vram_mb = ?3 AND ram_gb = ?4 AND ram_mhz = ?5")
    .bind(cpu, gpu, vramMb, ramGb, ramMhz);
  const existing = await select.first<{ id: number }>();
  if (existing) return existing.id;
  const created = await db.prepare(
    "INSERT INTO hardware_profiles (cpu_id, gpu_id, vram_mb, ram_gb, ram_mhz) VALUES (?1, ?2, ?3, ?4, ?5) ON CONFLICT DO NOTHING RETURNING id",
  ).bind(cpu, gpu, vramMb, ramGb, ramMhz).first<{ id: number }>();
  return created?.id ?? (await select.first<{ id: number }>())!.id;
}
