CREATE TABLE games (
  id TEXT PRIMARY KEY,
  title TEXT NOT NULL,
  igdb_id INTEGER,
  created_at INTEGER NOT NULL
);

CREATE TABLE releases (
  id TEXT PRIMARY KEY,
  game_id TEXT NOT NULL REFERENCES games(id),
  title TEXT NOT NULL,
  platform TEXT NOT NULL,
  kind TEXT NOT NULL CHECK (kind IN ('native', 'emulated')),
  year INTEGER,
  pcgw_page TEXT,
  intended_fps INTEGER,
  created_at INTEGER NOT NULL
);

CREATE TABLE release_ids (
  provider TEXT NOT NULL,
  value TEXT NOT NULL,
  release_id TEXT NOT NULL REFERENCES releases(id),
  PRIMARY KEY (provider, value)
);

CREATE TABLE game_versions (
  id INTEGER PRIMARY KEY,
  release_id TEXT NOT NULL REFERENCES releases(id),
  version TEXT NOT NULL,
  UNIQUE (release_id, version)
);

CREATE TABLE hardware_models (
  id INTEGER PRIMARY KEY,
  kind TEXT NOT NULL CHECK (kind IN ('cpu', 'gpu')),
  vendor TEXT,
  name TEXT NOT NULL,
  device_id TEXT,
  laptop INTEGER NOT NULL DEFAULT 0,
  perf_class INTEGER,
  score REAL,
  status TEXT NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'accepted', 'rejected')),
  UNIQUE (kind, name, laptop)
);

CREATE TABLE hardware_profiles (
  id INTEGER PRIMARY KEY,
  cpu_id INTEGER NOT NULL REFERENCES hardware_models(id),
  gpu_id INTEGER NOT NULL REFERENCES hardware_models(id),
  vram_mb INTEGER NOT NULL,
  ram_gb INTEGER NOT NULL,
  ram_mhz INTEGER NOT NULL,
  UNIQUE (cpu_id, gpu_id, vram_mb, ram_gb, ram_mhz)
);

CREATE TABLE settings_profiles (
  id INTEGER PRIMARY KEY,
  release_id TEXT NOT NULL REFERENCES releases(id),
  fingerprint TEXT NOT NULL DEFAULT '',
  coverage REAL,
  preset TEXT NOT NULL DEFAULT '',
  upscaler TEXT NOT NULL DEFAULT '',
  upscaler_quality TEXT NOT NULL DEFAULT '',
  frame_gen TEXT NOT NULL DEFAULT '',
  ray_tracing TEXT NOT NULL DEFAULT '',
  api TEXT NOT NULL DEFAULT '',
  settings_json TEXT,
  UNIQUE (release_id, fingerprint, preset, upscaler, upscaler_quality, frame_gen, ray_tracing, api)
);

CREATE TABLE emulator_versions (
  id INTEGER PRIMARY KEY,
  emulator TEXT NOT NULL,
  version TEXT NOT NULL,
  UNIQUE (emulator, version)
);

CREATE TABLE contributors (
  id INTEGER PRIMARY KEY,
  token_hash TEXT NOT NULL UNIQUE,
  created_at INTEGER NOT NULL,
  revoked_at INTEGER
);

CREATE TABLE sessions (
  id INTEGER PRIMARY KEY,
  contributor_id INTEGER NOT NULL REFERENCES contributors(id),
  client_session_id TEXT NOT NULL,
  content_hash TEXT NOT NULL UNIQUE,
  release_id TEXT NOT NULL REFERENCES releases(id),
  version_id INTEGER REFERENCES game_versions(id),
  hw_profile_id INTEGER NOT NULL REFERENCES hardware_profiles(id),
  cpu_id INTEGER NOT NULL,
  gpu_id INTEGER NOT NULL,
  settings_id INTEGER NOT NULL DEFAULT 0,
  emulator_version_id INTEGER REFERENCES emulator_versions(id),
  res_bucket INTEGER NOT NULL,
  os TEXT,
  driver TEXT,
  out_w INTEGER NOT NULL,
  out_h INTEGER NOT NULL,
  refresh INTEGER,
  render_w INTEGER,
  render_h INTEGER,
  active_s INTEGER NOT NULL,
  frames INTEGER NOT NULL,
  avg_fps REAL NOT NULL,
  median_fps REAL NOT NULL,
  p1_fps REAL NOT NULL,
  p01_fps REAL NOT NULL,
  displayed_fps REAL,
  emu_speed REAL,
  stutters INTEGER,
  cpu_avg REAL,
  gpu_avg REAL,
  vram_peak INTEGER,
  quality_json TEXT,
  status TEXT NOT NULL DEFAULT 'accepted' CHECK (status IN ('accepted', 'pending', 'outlier')),
  created_at INTEGER NOT NULL,
  UNIQUE (contributor_id, client_session_id)
);

CREATE INDEX sessions_cell ON sessions (release_id, gpu_id, cpu_id, res_bucket, settings_id);
CREATE INDEX sessions_created ON sessions (created_at);

CREATE TABLE dirty_cells (
  release_id TEXT NOT NULL,
  gpu_id INTEGER NOT NULL,
  cpu_id INTEGER NOT NULL,
  res_bucket INTEGER NOT NULL,
  settings_id INTEGER NOT NULL,
  PRIMARY KEY (release_id, gpu_id, cpu_id, res_bucket, settings_id)
) WITHOUT ROWID;

CREATE TABLE aggregates (
  release_id TEXT NOT NULL,
  gpu_id INTEGER NOT NULL,
  cpu_id INTEGER NOT NULL,
  res_bucket INTEGER NOT NULL,
  settings_id INTEGER NOT NULL,
  n_sessions INTEGER NOT NULL,
  n_contributors INTEGER NOT NULL,
  avg_p25 REAL NOT NULL,
  avg_p50 REAL NOT NULL,
  avg_p75 REAL NOT NULL,
  p1_p25 REAL NOT NULL,
  p1_p50 REAL NOT NULL,
  p1_p75 REAL NOT NULL,
  gpu_avg REAL,
  newest INTEGER NOT NULL,
  updated_at INTEGER NOT NULL,
  PRIMARY KEY (release_id, gpu_id, cpu_id, res_bucket, settings_id)
) WITHOUT ROWID;

CREATE TABLE rate_limits (
  key TEXT NOT NULL,
  day INTEGER NOT NULL,
  count INTEGER NOT NULL,
  PRIMARY KEY (key, day)
) WITHOUT ROWID;
