# 9. Privacy and contribution model

**Proposed.**

## Defaults

| Setting | Default |
| --- | --- |
| Local session recording | on (local only) |
| Community contributions | **off** |
| Automatic submission (when contributions are on) | on: sent when the game closes; review of each session is optional (changed 2026-12-06 at the user's request) |
| Include graphics settings | on once contributions are on, can be turned off |
| Community predictions (reading) | on; reading never requires contributing |
| Catalog and metadata lookups | on; can be turned off (offline mode) |

Turning contributions on is a screen of its own in My PC with: what is sent
(the exact field list), what is never sent, how deletion works, and the
example payload of the user's last session. One explicit "Turn on" button. No
pre-ticked box during setup.

## Contribution token

- On opt-in the client calls `POST /contributor/token`; the server returns a
  random 256-bit token; the server stores only its SHA-256. The client stores
  it with DPAPI (`ProtectedData`, CurrentUser scope) in
  `%LOCALAPPDATA%\ZerkSense5\community.json`.
- The token is not derived from hardware, account, or install. Reinstalling or
  "Reset identity" creates a new token; the old one can be deleted first.
- It exists only to allow deleting your own data and to cap one contributor's
  influence on aggregates.

## What is sent per session

Exactly the fields in [08](08-community-backend.md#submission-payload-post-sessions):
release ID, game version, CPU/GPU model names, PCI vendor:device ID, VRAM,
RAM size and speed, OS build number, GPU driver version, display size and
refresh, graphics API, render resolution, upscaler/FG/RT state, normalised
settings (optional), summary numbers, quality flags.

Never sent: real names, email, account names, Windows user name, machine name,
device or board serials, MAC addresses, local file paths, raw config files,
save games, screenshots, the local hardware profile hash, process lists, other
installed games.

Combination risk: rare hardware plus a niche game can still narrow down who
someone is. Therefore:

- the app does not call this anonymous; the notice says "pseudonymous" and
  explains the residual risk;
- public result pages never show contribution timestamps finer than the
  month, never show a session's token, and hide cells with fewer than 3
  contributors (they still feed broader classes).

## Controls

- Review queue: sessions waiting for approval with a "View payload" button
  (pretty-printed JSON, exactly what will be sent), Send / Discard.
- History: list of submitted sessions with server status (accepted, excluded
  as outlier, pending hardware mapping), Delete per item, Delete all and
  revoke.
- Turning contributions off: the queue is cleared, nothing more is sent,
  local recording continues; a prompt offers to delete existing contributions.

## Network metadata

- The Worker sees the client IP. It is used only for rate limiting as
  `HMAC(daily_salt, ip)`, kept 24 h, never joined to sessions.
- Requests to IGDB and other providers made by the Worker do not include the
  user's IP.
- Requests the client makes directly (Steam CDN, PCGamingWiki, SteamGridDB,
  ScreenScraper, libretro thumbnails, GOG) go from the user's IP to those
  services under their policies; the settings page lists them.

## System report export

My PC -> Export report writes a Markdown or JSON file with hardware, displays,
drivers and controller info. Excluded by default: machine name, user name,
board/disk/RAM serials, MAC addresses, full paths. A checkbox "Include
identifiers (for support)" adds serials and machine name, off by default and
reset after each export.

## Documentation

A `PRIVACY.md` in the repo and a page in the app (same text) describing the
above, the retention periods from [08](08-community-backend.md#retention-and-deletion),
the operator and how to request deletion without the token (contact route to
be decided by the project owner).
