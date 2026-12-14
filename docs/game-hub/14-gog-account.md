# 14. GOG account

Status: implemented. Code in `Core/Games/GogAccount.cs` (account, API
parsing), `Core/Games/GogContent.cs` and `Core/Games/GogAssembler.cs` (content
system parsing and the chunk downloader), `Core/Games/GogAccount.Content.cs`
(content-system installs), `Core/Games/GogAccount.Install.cs` (queue,
installer fallback, uninstall), `UI/MainViewModel.Gog.cs`,
`UI/GogSignInWindow.xaml` (window sign-in) and `UI/Hub/HubWindow.xaml.cs`
(`SignInToGog`, Couch Mode sign-in).

Self-tests: `GogTests` and `GogContentTests` in `Core/Diagnostics.cs`. The
content tests are offline: build choice, zlib and plain manifests, depot
choice by language, bitness and owned DLC, generation 1 manifests, depot
items, path safety, secure-link and open-link URLs, redistributable commands,
the setup script, play tasks, chunk assembly, resume after a network error,
refused chunks, generation 1 byte ranges, small-file containers, the queue
format and the uninstall guard.

Endpoint shapes were checked with unauthenticated requests on 2026-12-08:
token error, products with downloads, 302 for the library without a token,
and for the content system the public builds list (generation 2 and 1 items),
zlib build and depot manifests, generation 1 `repository.json` and depot
lists, the dependencies repository, `open_link`, and 401 for `secure_link`
without a token. The parsers were run against those real responses. The
content-system flow follows gogdl (Heroic), Heroic's Windows setup code and
lgogdownloader. A real sign-in, download and install have not been run by the
developer of this change; they need a GOG account.

## Sign-in

GOG Galaxy's public OAuth client, the one open-source GOG clients use:

- Page: `https://auth.gog.com/auth?client_id=46899977096215655&redirect_uri=https%3A%2F%2Fembed.gog.com%2Fon_login_success%3Forigin%3Dclient&response_type=code&layout=client2`.
- The window opens it in `GogSignInWindow` (WebView2, data in
  `%LOCALAPPDATA%\ZerkSense5\webview-gog`). Couch Mode opens it on its browser
  page (`BrowserView.Intercept`), so the on-screen keyboard works.
- When navigation reaches `https://embed.gog.com/on_login_success?...code=...`
  the navigation is cancelled and the code is passed on (`GogAuth.CodeFrom`
  accepts only that host and path). Couch Mode sends it to the app as
  `gog.command` `code:<code>` over the hub pipe; it is never logged.
- Exchange: `GET https://auth.gog.com/token?client_id&client_secret&grant_type=authorization_code&code&redirect_uri`.
  Refresh: the same with `grant_type=refresh_token&refresh_token=...`. GOG
  rotates refresh tokens, so each refresh saves the new pair.
- Tokens (`user_id`, name, refresh, access, expiry) are DPAPI-encrypted
  (current user) in `gog-account.bin`, as Steam's are in `steam-account.bin`.
  The access token is refreshed a minute before it expires and once more after
  a 401.

## Owned library

- `GET https://embed.gog.com/userData.json` (Bearer) gives `username`.
- `GET https://embed.gog.com/account/getFilteredProducts?mediaType=1&page=N`
  (Bearer), all pages up to `totalPages`. Kept: `worksOn.Windows` true, not
  `isMovie`, not `isGame: false`. Without a valid token GOG answers with a 302
  to its login page, which the client (no automatic redirects) treats as signed
  out and refreshes.
- Stored in `owned_games` with `store = 'gog'` (`LibraryStore.GogOwned`,
  `ReplaceGogOwned`); the table already had the store column, so no schema
  change. Steam rows are untouched by GOG updates and the reverse.
- Keys are `gog:<product id>`, the same as installed games from
  `HKLM\SOFTWARE\WOW6432Node\GOG.com\Games`, so an owned game is replaced by the
  installed entry once the registry scan finds it.
- Synced 20 s after start, then every 6 hours, and on Update now.
- Art comes from the existing pipeline, which already reads `api.gog.com/v2/games/<id>` for `gog:` keys.

## Install without GOG Galaxy

The user picks a fixed drive (`GogDrives.Choice`, shown with the same menu and
sheet as Steam's drive choice). Target: `<drive>\GOG Games\<title>`. Every
install first tries GOG's content system, the way GOG Galaxy, Heroic (gogdl)
and lgogdownloader install games: no installer window and no UAC prompt for
the game itself. Only when that can't serve the game does it fall back to
GOG's offline installer. The log says which path was used and why.

### Content system

Code: `GogContent` (parsing, paths, links), `GogAssembler` (downloads and
reassembly), `GogAccount.Content.cs` (the flow). Staging folder:
`<drive>\GOG Games\.downloads\<id>\content`.

1. Builds: `GET https://content-system.gog.com/products/<id>/os/windows/builds?generation=2`
   (Bearer, also public). The first item with `branch: null` and generation 1
   or 2 is used (items are newest first). No items, a 404, or no public build
   means fallback.
2. Build manifest: `GET <link>` from that item. Generation 2 links point to
   `cdn.gog.com/content-system/v2/meta/xx/yy/<hash>`, zlib-compressed JSON
   (`ZLibStream`; plain JSON is accepted too). Fields used: `baseProductId`,
   `buildId`, `depots` (`productId`, `manifest`, `size`, `compressedSize`,
   `languages`, `osBitness`), `products` (`productId`, `name`,
   `temp_executable`), `dependencies`, `scriptInterpreter`. Generation 1
   links point to `content-system/v1/manifests/<id>/windows/<timestamp>/repository.json`
   (`product.rootGameID`, `timestamp`, `depots` with `gameIDs`, `languages`
   as names such as English and Neutral, `systems`, `redist` entries for
   redistributables, `support_commands`).
3. Depots: the game's own product id plus every DLC id in `owned` from
   `GET https://embed.gog.com/user/data/games`. Language: the depot language
   that equals the Windows UI culture (`de-DE`), else the same language
   (`de-AT` picks `de-DE`, `German` for generation 1), else `en-US`, else any
   English, else the first; `*` and `Neutral` depots always come. Depots with
   `osBitness` are used only when it lists 64.
4. Secure links: `GET https://content-system.gog.com/products/<product>/secure_link?_version=2&generation=2&path=/`
   (generation 1: `type=depot&path=/windows/<timestamp>/`) with the Bearer
   token, per product. The answer's `urls` are ordered with non-fallback
   endpoints first, then by `priority`; `supports_generation` filters them. A
   chunk URL is `url_format` with every `{key}` replaced by `parameters`, and
   `/<xx>/<yy>/<compressedMd5>` appended to `path` (generation 1: `/main.bin`).
   No link for the game means fallback; no link for a DLC skips that DLC and
   says so. A 401, 403 or 410 on a chunk asks for a new secure link (at most
   every 20 s per product).
5. Depot manifests: `https://gog-cdn-fastly.gog.com/content-system/v2/meta/<xx>/<yy>/<hash>`
   (zlib JSON, `depot.items`) or the generation 1 depot list next to
   `repository.json` (`depot.files` with `offset`, `size`, `hash`, `support`,
   `directory`). `DepotFile` items have `chunks` (`md5`, `size`,
   `compressedMd5`, `compressedSize`), an optional whole-file `md5`, `flags`
   (`support` files go to the staging `support\<product>` folder, as gogdl
   does) and an optional `sfcRef` (`offset`, `size`) into the depot's
   `smallFilesContainer`. `DepotDirectory` items are created at the end;
   `DepotLink` items are skipped (Unix only). Chunk and manifest ids must be
   hashes; anything else stops the content path.
6. Path safety (`GogContent.SafePath`): a path from any manifest is refused
   when it is empty, starts with `\\`, has a `:` (drive letters and alternate
   streams), has a segment that is empty, `.`, `..` or only dots and spaces,
   has invalid file name characters or a reserved device name, or ends up
   outside the folder after `Path.GetFullPath`. One refused path stops the
   content path before anything is written, and the installer is used
   instead.
7. Redistributables: the build's `dependencies` (plus `ISI` when
   `scriptInterpreter` is set; generation 1 uses the `redist` ids).
   `GET https://content-system.gog.com/dependencies/repository?generation=2`
   gives `repository_manifest` (zlib JSON with `depots`: `dependencyId`,
   `manifest`, `executable.path`, `executable.arguments`, `readableName`).
   Their file lists are at `.../content-system/v2/dependencies/meta/<xx>/<yy>/<hash>`
   and their files are downloaded through `GET .../open_link?generation=2&_version=2&path=/dependencies/store/`.
   As in gogdl, a dependency whose `executable.path` starts with `__redist`
   (DirectX, Visual C++, .NET, PhysX, XNA, OpenAL) is downloaded to the
   staging `redist` folder and run; any other (DOSBox, ScummVM, nGlide) is
   part of the game and goes into the game folder.
8. Free space: the size of every file still to write, plus small-file
   containers, plus 256 MB must be free on the drive.
9. Download (`GogAssembler`): every chunk is a piece; 8 pieces download in
   parallel, each checked against `compressedMd5`, unpacked with `ZLibStream`
   and checked against `md5` and `size`, then written at its offset into the
   final file (`RandomAccess`, the file is created at its full size). A
   piece that fails its check is fetched again up to three times, then the
   install stops. Network errors are retried six times with other endpoints,
   then the download stops and stays queued. Generation 1 files are read from
   `main.bin` with `Range` requests in 16 MB pieces and checked with the
   file's `hash` once complete. Small files with `sfcRef` come from the
   container: it is downloaded as one staged file, each small file is cut out
   and checked against its md5; one that doesn't match is downloaded from its
   own chunks.
10. Resume: `progress.txt` in the staging folder lists every finished piece
    and file (by path, index and md5; a removed entry is written as `-<key>`).
    After a restart only missing pieces are downloaded; a file that was
    partly written before is read back and checked against every chunk md5
    and its whole md5 before it counts. A file that fails is downloaded once
    more, then the install stops.
11. Setup steps, after all files are in place (stage Installing):
    redistributables run with their own `executable.arguments` (`.msi`
    through `msiexec /i`); then, for each installed product, GOG's script
    interpreter (`__redist\ISI\scriptinterpreter.exe`) when
    `scriptInterpreter` is set, else the product's `temp_executable` from the
    support folder, or for generation 1 the matching `support_commands`.
    Those get the same arguments GOG Galaxy and Heroic pass:
    `/VERYSILENT /DIR="<target>" /Language=<english name> /LANG=... /lang-code=<code> /ProductId=<id> /galaxyclient /buildId=<id> /versionName="<version>" [/supportDir="<support>"] /nodesktopshorctut /nodesktopshortcut`.
    Every file that runs must have a valid Authenticode signature, else it is
    skipped. When the app is elevated (the release exe is
    requireAdministrator) each step runs hidden, up to 20 minutes. When it
    isn't, all steps go into one `setup.cmd` (UTF-8, `%` escaped, each exit
    code appended to `setup-results.txt`) started once with `runas`; if that
    is declined, the game is still finished and the message lists what was
    skipped. Redistributable exit codes 0, 1638, 1641, 3010 and 5100 count as
    success; setup steps need 0.
12. Registration: the primary `FileTask` play task of `goggame-<id>.info`
    (else the first `game` FileTask) gives the exe, arguments and working
    folder. The app writes `HKLM\SOFTWARE\WOW6432Node\GOG.com\Games\<id>`
    (`path`, `gameName`, `gameID`, `productID`, `buildId`, `ver`, `language`,
    `exe`, `exeFile`, `workingDir`, `launchParam`, `launchCommand`), which the
    library scan already reads, and adds the game to
    `%LOCALAPPDATA%\ZerkSense5\gog-content.json` (id, name, folder, exe,
    build, version). The library scan also reads that file, so the game is
    found even when the registry key could not be written.

Cancel, or a refused file, removes the game folder when this install created
it (`GogQueued.Created`, and only when the folder sits directly in the chosen
GOG Games folder), plus the staging folder. Closing the app or a network
error keeps both. The queue entry remembers `Method` (`content` or
`installer`), so a resumed install never switches paths half way.

Falls back to the installer (logged with the reason) when: no builds or no
public build, a manifest is missing or can't be read, no depot for Windows, no
secure link for the game, the redistributables list is missing, or a
manifest path is refused. A game folder this install created is removed
first.

`InstallSize.GogAsync` shows the content-system download size (sum of
`compressedSize` of the game's depots in the user's language, without DLCs)
from the public builds list, and the installer size when that fails.

### Offline installer (fallback)

Code: `Core/Games/GogAccount.Install.cs` (`GogSetup`, `GogQueue`, the install
part of `GogAccount`). Downloads in `<drive>\GOG Games\.downloads\<id>\<package>`.

1. `GET https://api.gog.com/products/<id>?expand=downloads,expanded_dlcs`
   (Bearer). Pick `os = windows`, language from the Windows UI language (GOG
   codes: `cz`, `jp`, `br` differ from ISO), else English, else any; newest
   `version` with numeric ordering.
2. At least twice the installer size must be free when a download starts
   fresh.
3. Each file's `downlink` is fetched with the token and returns JSON with the
   CDN link and a `checksum` link. The CDN link is downloaded without the
   token, following redirects, into `<file id>.part`; the final name comes from
   `Content-Disposition` or the final URL, so Inno Setup finds its `.bin` parts
   next to the `.exe`.
4. Verification per file (`GogSetup.Accept`): a valid Authenticode signature
   is enough (only `.exe` files are checked). A file without a signature
   (`TRUST_E_NOSIGNATURE`, `TRUST_E_SUBJECT_FORM_UNKNOWN`, `TRUST_E_PROVIDER_UNKNOWN`)
   must match the `md5` attribute of the checksum XML. A file whose signature
   is present but invalid is refused, as is an unsigned file without a
   matching checksum. A refused file is deleted and the install stops.
5. Installer type: the first 32 MB of the setup are searched for `Inno Setup`
   (ASCII and UTF-16) or `JR.Inno.Setup`. Inno Setup runs
   `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /DIR="<target>"` from the
   elevated app (GOG installers write to HKLM). Games themselves still start
   through `ShellLaunch` without admin rights.
6. The base game counts as installed when the exit code is 0 and either
   `HKLM\SOFTWARE\WOW6432Node\GOG.com\Games\<id>` has an existing `path` or
   the target folder has an .exe other than `unins*.exe`. If the silent run
   fails that check, or the installer is not Inno Setup, the installer opens
   normally (Inno Setup with the folder filled in) and the user is told to
   finish it there; the result is checked again when it closes. All of this
   is logged.
7. Extras, after the base game, into the same folder with the same checks:
   the Windows language pack in the user's language from `language_packs`,
   only when the base installer is in another language; then every entry of
   `expanded_dlcs` whose id is in `GET https://embed.gog.com/user/data/games`
   (`owned`, which includes DLC ids) and that has a Windows installer. A
   failed extra is reported but does not undo the game.
8. Success triggers a library rescan.

Resume: the queue (product id, name, drive folder, install method, whether
the game folder was created, file names and finished installer files) is kept in `%LOCALAPPDATA%\ZerkSense5\gog-installs.json`. A `.part`
file is continued with `Range: bytes=<size>-`; a 200 answer starts it again, a
416 drops it and starts again once. When the app closes, the download stops
and both the files and the queue stay; ten seconds after the next start (when
signed in) every queued install continues without asking and shows in the
Downloads card. A network or disk error also keeps them, and Install
continues them. The download folder and the queue entry are removed after
success, cancel, a refused file or a failed installer.

Installs run one at a time; others wait as Queued. Progress is a
`StoreDownload` with key `gog:<id>` in `GogState.Downloads`;
`GameManager.Downloads` merges Steam's and GOG's lists for both UIs. Queued
and downloading GOG items can be cancelled (`cancel:<id>`); a running
installer or setup step cannot. Errors are put in `GogState.Message`, shown in Settings, as
the Library error line in the window and as a toast in Couch Mode.

## Uninstall

For `gog:` keys the menu item is Uninstall. After a confirmation (a Yes/No
dialog in the window, a sheet in Couch Mode):

- A game in `gog-content.json` has no uninstaller. Its folder is deleted only
  when `GogInstalls.CanRemove` passes: the folder is the one recorded for
  that id, fully qualified, at least two levels below the drive root, not a
  Windows, Program Files or user profile folder, it exists, and the GOG
  registry `path` (if any) is the same folder. Then the registry key is
  removed (only when its `path` matches) and so is the record. A record whose
  folder is gone is dropped and the normal uninstall below runs.
  Redistributables and anything the setup steps registered stay installed.
- Otherwise the app runs `unins000.exe` in the folder from the GOG registry
  key, else the GOG `uninstallCommand` or the `<id>_is1` `UninstallString`
  from the Windows uninstall keys, with
  `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART`, and waits for it. Without an
  uninstaller it opens Windows settings as before.

The library is rescanned afterwards. Couch Mode sends `uninstall:<id>`,
because deleting the folder and the registry key, and the uninstaller, need
the app's administrator rights.

## Couch Mode

Like Steam: only the app owns the live account. HubHost sends `gog` state
and the owned list inside `library`; Couch Mode's mirror sends `gog.command`
(`code:`, `failed:`, `signout`, `refresh`, `install:<id>:<folder>`,
`cancel:<id>`, `uninstall:<id>`).

## Open points

- Content-system installs are not updated: a newer build is not detected.
- Beta branches and choosing a language or DLCs are not offered.
- In the installer fallback only Inno Setup installers run silently; anything
  else opens normally.
- Removing a single DLC is not offered; uninstall removes everything in the
  folder.
