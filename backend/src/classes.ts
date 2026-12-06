type GpuArch = "gcn" | "pascal" | "turing" | "ampere" | "ada" | "blackwell" | "rdna1" | "rdna2" | "rdna3" | "rdna4" | "alchemist" | "battlemage";
type CpuArch = "zen+" | "zen2" | "zen3" | "zen4" | "zen5" | "skylake" | "rocketlake" | "alderlake" | "raptorlake" | "arrowlake";

const GPU_ARCH: Record<GpuArch, number> = {
  gcn: 0.72, pascal: 1, turing: 1.13, ampere: 0.75, ada: 0.77, blackwell: 0.82,
  rdna1: 1.03, rdna2: 1.07, rdna3: 1.22, rdna4: 1.48, alchemist: 0.49, battlemage: 0.8,
};

const CPU_ARCH: Record<CpuArch, number> = {
  "zen+": 0.88, zen2: 1, zen3: 1.18, zen4: 1.3, zen5: 1.37,
  skylake: 0.95, rocketlake: 1.07, alderlake: 1.22, raptorlake: 1.25, arrowlake: 1.18,
};

const GPUS: Record<string, [number, number, GpuArch]> = {
  gtx1050: [640, 1455, "pascal"], gtx1050ti: [768, 1392, "pascal"], gtx10603gb: [1152, 1708, "pascal"], gtx1060: [1280, 1708, "pascal"],
  gtx10606gb: [1280, 1708, "pascal"], gtx1070: [1920, 1683, "pascal"], gtx1070ti: [2432, 1683, "pascal"], gtx1080: [2560, 1733, "pascal"],
  gtx1080ti: [3584, 1582, "pascal"],
  gtx1650: [896, 1665, "turing"], gtx1650super: [1280, 1725, "turing"], gtx1660: [1408, 1785, "turing"], gtx1660super: [1408, 1785, "turing"],
  gtx1660ti: [1536, 1770, "turing"], rtx2060: [1920, 1680, "turing"], rtx2060super: [2176, 1650, "turing"], rtx2070: [2304, 1620, "turing"],
  rtx2070super: [2560, 1770, "turing"], rtx2080: [2944, 1710, "turing"], rtx2080super: [3072, 1815, "turing"], rtx2080ti: [4352, 1545, "turing"],
  rtx3050: [2560, 1777, "ampere"], rtx3060: [3584, 1777, "ampere"], rtx3060ti: [4864, 1665, "ampere"], rtx3070: [5888, 1725, "ampere"],
  rtx3070ti: [6144, 1770, "ampere"], rtx3080: [8704, 1710, "ampere"], rtx3080ti: [10240, 1665, "ampere"], rtx3090: [10496, 1695, "ampere"],
  rtx3090ti: [10752, 1860, "ampere"],
  rtx4060: [3072, 2460, "ada"], rtx4060ti: [4352, 2535, "ada"], rtx4070: [5888, 2475, "ada"], rtx4070super: [7168, 2475, "ada"],
  rtx4070ti: [7680, 2610, "ada"], rtx4070tisuper: [8448, 2610, "ada"], rtx4080: [9728, 2505, "ada"], rtx4080super: [10240, 2550, "ada"],
  rtx4090: [16384, 2520, "ada"],
  rtx5050: [2560, 2570, "blackwell"], rtx5060: [3840, 2497, "blackwell"], rtx5060ti: [4608, 2572, "blackwell"], rtx5070: [6144, 2512, "blackwell"],
  rtx5070ti: [8960, 2452, "blackwell"], rtx5080: [10752, 2617, "blackwell"], rtx5090: [21760, 2407, "blackwell"],
  rx470: [2048, 1206, "gcn"], rx480: [2304, 1266, "gcn"], rx570: [2048, 1244, "gcn"], rx580: [2304, 1340, "gcn"], rx590: [2304, 1545, "gcn"],
  rxvega56: [3584, 1471, "gcn"], rxvega64: [4096, 1546, "gcn"],
  rx5500xt: [1408, 1845, "rdna1"], rx5600xt: [2304, 1560, "rdna1"], rx5700: [2304, 1725, "rdna1"], rx5700xt: [2560, 1905, "rdna1"],
  rx6400: [768, 2321, "rdna2"], rx6500xt: [1024, 2815, "rdna2"], rx6600: [1792, 2491, "rdna2"], rx6600xt: [2048, 2589, "rdna2"],
  rx6650xt: [2048, 2635, "rdna2"], rx6700: [2304, 2450, "rdna2"], rx6700xt: [2560, 2581, "rdna2"], rx6750xt: [2560, 2600, "rdna2"],
  rx6800: [3840, 2105, "rdna2"], rx6800xt: [4608, 2250, "rdna2"], rx6900xt: [5120, 2250, "rdna2"], rx6950xt: [5120, 2310, "rdna2"],
  rx7600: [2048, 2655, "rdna3"], rx7600xt: [2048, 2755, "rdna3"], rx7700xt: [3456, 2544, "rdna3"], rx7800xt: [3840, 2430, "rdna3"],
  rx7900gre: [5120, 2245, "rdna3"], rx7900xt: [5376, 2400, "rdna3"], rx7900xtx: [6144, 2500, "rdna3"],
  rx9060xt: [2048, 3130, "rdna4"], rx9070: [3584, 2520, "rdna4"], rx9070xt: [4096, 2970, "rdna4"],
  arca380: [1024, 2000, "alchemist"], arca580: [3072, 2000, "alchemist"], arca750: [3584, 2400, "alchemist"], arca770: [4096, 2400, "alchemist"],
  arcb570: [2304, 2750, "battlemage"], arcb580: [2560, 2850, "battlemage"],
};

const CPUS: Record<string, [number, number, CpuArch, boolean?]> = {
  r2600: [6, 3.9, "zen+"], r2600x: [6, 4.2, "zen+"], r2700: [8, 4.1, "zen+"], r2700x: [8, 4.3, "zen+"],
  r3600: [6, 4.2, "zen2"], r3600x: [6, 4.4, "zen2"], r3700x: [8, 4.4, "zen2"], r3800x: [8, 4.5, "zen2"], r3900x: [12, 4.6, "zen2"],
  r3950x: [16, 4.7, "zen2"], r4500: [6, 4.1, "zen2"], r4600g: [6, 4.2, "zen2"],
  r5500: [6, 4.2, "zen3"], r5600: [6, 4.4, "zen3"], r5600x: [6, 4.6, "zen3"], r5600g: [6, 4.4, "zen3"], r5700x: [8, 4.6, "zen3"],
  r5700g: [8, 4.6, "zen3"], r5800x: [8, 4.7, "zen3"], r5900x: [12, 4.8, "zen3"], r5950x: [16, 4.9, "zen3"],
  r5600x3d: [6, 4.4, "zen3", true], r5700x3d: [8, 4.1, "zen3", true], r5800x3d: [8, 4.5, "zen3", true],
  r7500f: [6, 5.0, "zen4"], r7600: [6, 5.1, "zen4"], r7600x: [6, 5.3, "zen4"], r7700: [8, 5.3, "zen4"], r7700x: [8, 5.4, "zen4"],
  r7900: [12, 5.4, "zen4"], r7900x: [12, 5.6, "zen4"], r7950x: [16, 5.7, "zen4"], r8600g: [6, 5.0, "zen4"], r8700g: [8, 5.1, "zen4"],
  r7800x3d: [8, 5.0, "zen4", true], r7900x3d: [12, 5.6, "zen4", true], r7950x3d: [16, 5.7, "zen4", true],
  r9600: [6, 5.2, "zen5"], r9600x: [6, 5.4, "zen5"], r9700x: [8, 5.5, "zen5"], r9900x: [12, 5.6, "zen5"], r9950x: [16, 5.7, "zen5"],
  r9800x3d: [8, 5.2, "zen5", true], r9900x3d: [12, 5.5, "zen5", true], r9950x3d: [16, 5.7, "zen5", true],
  "i5-8400": [6, 4.0, "skylake"], "i5-8600k": [6, 4.3, "skylake"], "i7-8700": [6, 4.6, "skylake"], "i7-8700k": [6, 4.7, "skylake"],
  "i5-9400": [6, 4.1, "skylake"], "i5-9600k": [6, 4.6, "skylake"], "i7-9700k": [8, 4.9, "skylake"], "i9-9900k": [8, 5.0, "skylake"],
  "i3-10100": [4, 4.3, "skylake"], "i5-10400": [6, 4.3, "skylake"], "i5-10600k": [6, 4.8, "skylake"], "i7-10700": [8, 4.8, "skylake"],
  "i7-10700k": [8, 5.1, "skylake"], "i9-10900k": [10, 5.3, "skylake"],
  "i5-11400": [6, 4.4, "rocketlake"], "i5-11600k": [6, 4.9, "rocketlake"], "i7-11700k": [8, 5.0, "rocketlake"], "i9-11900k": [8, 5.3, "rocketlake"],
  "i3-12100": [4, 4.3, "alderlake"], "i5-12400": [6, 4.4, "alderlake"], "i5-12600k": [6, 4.9, "alderlake"], "i7-12700": [8, 4.9, "alderlake"],
  "i7-12700k": [8, 5.0, "alderlake"], "i9-12900k": [8, 5.2, "alderlake"],
  "i5-13400": [6, 4.6, "raptorlake"], "i5-13600k": [6, 5.1, "raptorlake"], "i7-13700": [8, 5.2, "raptorlake"], "i7-13700k": [8, 5.4, "raptorlake"],
  "i9-13900k": [8, 5.8, "raptorlake"], "i9-13900ks": [8, 6.0, "raptorlake"],
  "i5-14400": [6, 4.7, "raptorlake"], "i5-14600k": [6, 5.3, "raptorlake"], "i7-14700": [8, 5.4, "raptorlake"], "i7-14700k": [8, 5.6, "raptorlake"],
  "i9-14900k": [8, 6.0, "raptorlake"], "i9-14900ks": [8, 6.2, "raptorlake"],
  "u5-245k": [6, 5.2, "arrowlake"], "u7-265k": [8, 5.5, "arrowlake"], "u9-285k": [8, 5.7, "arrowlake"],
};

const STEP = Math.log(1.12);
const GPU_REFERENCE = 1280 * 1.708;
const CPU_REFERENCE = 4.2;

export function gpuKey(name: string): string {
  return name.toLowerCase().replace(/\b(nvidia|amd|ati|intel|geforce|radeon|graphics)\b/g, "").replace(/[^a-z0-9]/g, "");
}

export function cpuKey(name: string): string | null {
  const n = name.toLowerCase();
  const intel = /\bi([3579])-(\d{4,5})([a-z]*)/.exec(n);
  if (intel) return `i${intel[1]}-${intel[2]}${intel[3].replace(/f$/, "")}`;
  const ultra = /\bultra\s*([579])\s*(\d{3})([a-z]*)/.exec(n);
  if (ultra) return `u${ultra[1]}-${ultra[2]}${ultra[3].replace(/f$/, "")}`;
  const ryzen = /\bryzen\s*[3579]\s*(\d{4})(x3d|xt|x|g|f)?\b/.exec(n);
  if (ryzen) return `r${ryzen[1]}${ryzen[2] === "xt" ? "x" : ryzen[2] ?? ""}`;
  return null;
}

function toClass(score: number): number {
  return Math.round(Math.log(score) / STEP);
}

export function gpuClass(name: string, laptop: boolean): { score: number; perfClass: number } | null {
  if (laptop) return null;
  const spec = GPUS[gpuKey(name)];
  if (!spec) return null;
  const [shaders, mhz, arch] = spec;
  const score = Math.round(100 * Math.pow((shaders * mhz / 1000 * GPU_ARCH[arch]) / GPU_REFERENCE, 0.85));
  return { score, perfClass: toClass(score) };
}

export function cpuClass(name: string): { score: number; perfClass: number } | null {
  const key = cpuKey(name);
  const spec = key ? CPUS[key] : undefined;
  if (!spec) return null;
  const [cores, ghz, arch, x3d] = spec;
  const score = Math.round(100 * ghz * CPU_ARCH[arch] * Math.pow(Math.min(cores, 8) / 6, 0.3) * (x3d ? 1.2 : 1) / CPU_REFERENCE);
  return { score, perfClass: toClass(score) };
}

export function modelClass(kind: "cpu" | "gpu", name: string, laptop: boolean): { score: number; perfClass: number } | null {
  return kind === "gpu" ? gpuClass(name, laptop) : cpuClass(name);
}

export async function classify(db: D1Database): Promise<number> {
  const rows = (await db.prepare("SELECT id, kind, name, laptop, score, perf_class FROM hardware_models")
    .all<{ id: number; kind: "cpu" | "gpu"; name: string; laptop: number; score: number | null; perf_class: number | null }>()).results;
  const writes = [];
  for (const r of rows) {
    const c = modelClass(r.kind, r.name, r.laptop === 1);
    const score = c?.score ?? null;
    const perfClass = c?.perfClass ?? null;
    if (score === r.score && perfClass === r.perf_class) continue;
    writes.push(db.prepare("UPDATE hardware_models SET score = ?1, perf_class = ?2 WHERE id = ?3").bind(score, perfClass, r.id));
  }
  if (writes.length > 0) await db.batch(writes);
  return writes.length;
}
