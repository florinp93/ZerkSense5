# 6. Configuration discovery and interpretation

All **Proposed**. Read-only in every phase covered here.

## Pipeline

```
Release identified
  -> PCGW config locations ({{Game data/config}} rows)        [PcgwInfo v3]
  -> PathResolver (PCGW path templates, env vars, store paths, Steam user IDs)
  -> Candidate files / registry keys (scoped, size-capped)
  -> FormatSniffer -> Parser (INI, JSON, XML, YAML-subset, TOML, CFG/CONF, KV, registry)
  -> Flattened entries: (path, section, key, rawValue, valueType)
  -> SemanticMatcher (engine pack + game pack + generic rules)
  -> NormalizedSetting list with status and confidence
  -> ConfigSnapshot (stored with the performance session)
```

### Locations

- PCGamingWiki's `{{Game data/config|Windows|...}}` rows use path templates
  such as `{{p|localappdata}}\Game\Saved\Config\Windows\`, `{{p|game}}`,
  `{{p|uid}}`, `{{p|steam}}`, `{{p|hkcu}}\Software\...`. `PcgwInfo` grows a
  `ConfigLocations` list (raw template strings) and moves to version 3.
- `PathResolver` maps templates: `game` -> `Installation.InstallDir`,
  `localappdata`, `appdata`, `userprofile\Documents` (known-folder API, so
  redirected Documents works), `steam` -> Steam path, `uid` -> enumerate
  `userdata\<id>` folders, registry hives.
- Engine fallback locations when PCGW has nothing: UE4/5
  `%LOCALAPPDATA%\<Project>\Saved\Config\Windows*\GameUserSettings.ini`
  (project name from the `<Project>\Binaries\Win64` layout), Unity
  `HKCU\Software\<Company>\<Product>` (from `app.info` in `*_Data`), Source
  `cfg\config.cfg` / `video.txt`, id Tech `*.cfg` under Saved Games.
- Scope limits: only resolved candidate paths, depth ≤ 2 below a resolved
  directory, files ≤ 2 MB, extensions in the known set, no symlink following
  outside the root. Never Documents or AppData as a whole.

### Formats

Own small parsers (no packages): INI (sections, `;`/`#` comments, duplicate
keys kept as arrays), JSON (`System.Text.Json`), XML (`XDocument`, attributes
and leaf elements), TOML and YAML subset (scalars, tables/maps, arrays of
scalars; anything else -> `Unsupported` for that file), CFG/CONF/KV
(`key value`, `key=value`, `"key" "value"`, Source `seta` syntax), registry
values (DWORD, string, binary flagged unsupported). Unity `PlayerPrefs` stores
ints with a `_h<hash>` suffix and floats as DWORD bit patterns: handled in the
Unity pack. Binary/encrypted files are recorded as `Unsupported` with no
contents read beyond the sniff.

## Semantic matching

Each flattened entry becomes a token list:

1. Split on `.`, `_`, `-`, `/`, space, camel case and digit boundaries;
   lowercase. `r.ShadowQuality` -> `[r, shadow, quality]`,
   `sg.ShadowQuality` -> `[sg, shadow, quality]`.
2. Drop prefixes known per engine (`r`, `sg`, `t`, `fx` in UE; `mat_`, `r_`
   in Source).
3. Expand aliases from a synonym table: `shadow|shadows|shdw`,
   `quality|detail|level|lod|q`, `aa|antialiasing|antialias|msaa|taa|fxaa`,
   `vsync|verticalsync|syncinterval|presentinterval`,
   `dlss|fsr|xess|upscal*|superresolution`, `rt|raytrac*|dxr|pathtrac*`,
   `ao|ambientocclusion|ssao|hbao|gtao`, `fps|framerate|maxfps|fpslimit|framecap`.
4. Include the section path (`[Graphics] Shadows=2` -> `[graphics, shadows]`).

Concept scoring: every concept (`shadow_quality`, `texture_quality`,
`resolution_output`, `resolution_scale`, `upscaler`, `upscaler_quality`,
`frame_generation`, `vsync`, `fps_limit`, `ray_tracing`, `motion_blur`, ... the
full list in the brief) has required tokens, optional tokens and a value
expectation (enum-like int, bool, float 0-1, resolution, string set).

`score = 0.5 * tokenMatch + 0.2 * sectionContext + 0.2 * valueTypeFit + 0.1 *
engineConvention`. Fuzzy token match uses Damerau-Levenshtein ≤ 1 for tokens
of length ≥ 5 only.

| Outcome | Rule |
| --- | --- |
| Verified | exact match in an approved game or engine pack for this game version range, value mapping known |
| Inferred | score ≥ 0.75, single best concept with margin ≥ 0.15, value type fits |
| Uncertain | score 0.5-0.75 or ambiguous between concepts |
| Unknown | below 0.5; stored only as a key name hash for fingerprinting if allowlisted, never interpreted |
| Unsupported | file or value type not parseable |

Values are never assumed comparable across games. A normalised setting holds:

```csharp
sealed record NormalizedSetting(
    string Concept, string SourcePath, string Key, string RawValue,
    string? NormalizedValue,       // "high", "on", "2560x1440", "0.67"
    string? NormalizedScale,       // "off|low|medium|high|ultra" when known
    SettingStatus Status, double Confidence, string Evidence);  // pack id or rule id
```

`NormalizedValue` stays null unless a pack provides the value mapping or the
value is self-describing (booleans, explicit resolutions, named presets like
"Ultra").

## Knowledge packs

Declarative JSON, schema-validated, versioned, no code, no regex with
backtracking constructs (only literal keys and simple globs).

```json
{
  "schema": "zs5.config-pack/1",
  "id": "engine.ue4",
  "version": 3,
  "appliesTo": { "engine": "Unreal Engine 4" },
  "files": [{ "template": "{localappdata}\\{ueProject}\\Saved\\Config\\Windows*\\GameUserSettings.ini", "format": "ini" }],
  "mappings": [
    { "section": "ScalabilityGroups", "key": "sg.ShadowQuality", "concept": "shadow_quality",
      "values": { "0": "low", "1": "medium", "2": "high", "3": "epic", "4": "cinematic" } },
    { "section": "/Script/Engine.GameUserSettings", "key": "ResolutionSizeX", "concept": "resolution_output_width" }
  ]
}
```

Game packs use `"appliesTo": { "release": "<server release id>", "versions":
[">=1.2"] }` and override engine packs. Precedence: game pack (matching
version) > engine pack > generic rules.

Distribution: the Worker serves `GET /v1/knowledge/index` (pack ids, versions,
SHA-256) and `GET /v1/knowledge/pack/{id}/{version}`. The client verifies the
hash from the index and the JSON schema before caching under
`%LOCALAPPDATA%\ZerkSense5\knowledge\`. An optional Ed25519 signature over
the index (public key in the exe) is recommended once the review flow exists.

Community submissions: a user proposes a mapping (concept, key, value map,
release, version, evidence from guided discovery); it lands in a review queue
in D1; a maintainer approves it into a pack version. Nothing user-submitted is
served before approval.

## Differential analysis and guided discovery

- Snapshots are taken before launch, ~60 s after the first frame, and after
  exit (core: `GameStarted`/`GameStopped`, frame tracker first present).
- Diff: per entry, `added`, `removed`, `changed(old,new)`.
- Guided discovery (opt-in, per game): the user picks a concept ("Shadows"),
  changes only that option in the game, applies, and returns. The app diffs.
  Changed keys get one observation each. After ≥ 2 consistent observations
  where a key changed and others did not (or changed inconsistently), the key
  becomes a candidate with confidence = consistent / total observations,
  capped at 0.9 until a maintainer approves it. Value mapping comes from the
  labels the user picked in each round.
- A key that changes in every round regardless of the chosen concept (e.g.
  `LastConfirmedTime`, window position) is marked as noise for that game.

## Fingerprints

- Input: allowlisted entries only = Verified and Inferred concepts plus keys
  from approved packs. Never Unknown entries' values, never paths.
- Canonical form: entries sorted by `(concept or packKey)`, values normalised
  (trimmed, lowercased, floats to 4 significant digits), joined as
  `concept=value\n`.
- `fingerprint = base32(SHA-256(packIds+versions + "\n" + canonical))[..20]`
  plus `coverage = interpretedConcepts / expectedConceptsForGame` (expected
  set from the pack, or the count of Inferred+Verified+Uncertain if no pack).
- Fingerprint equality with coverage < 0.8 is shown as "Similar settings
  (partial)", never "Same settings".

## Safety

- No writes to game configuration in these phases. The parser layer has no
  write API.
- The future "Optimize for my PC" only writes Verified, `writable: true`
  mappings, after a backup to `%LOCALAPPDATA%\ZerkSense5\config-backups\`,
  a preview, explicit approval, and with one-click restore; specified in
  [11](11-roadmap.md) phase 17.
