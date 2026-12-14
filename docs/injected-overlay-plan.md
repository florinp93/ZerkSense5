# Injected overlay: plan

Goal: draw the performance overlay and the Couch Mode overlay inside the game's
own frames, so they show over exclusive-fullscreen games and the Couch Mode
overlay can take controller input from the game. The window overlays stay as
they are and remain the default for every game that is not cleared for
injection.

This reverses the "injection is out of scope" decision in
`performance-overlay-plan.md` for games that pass the safety gate below. Frame
data still comes from ETW; the injected code only draws.

## Safety gate (done)

`Core/Games/InjectionSafety.cs` decides per game, before anything is injected:

| Verdict | When | Injected by default |
| --- | --- | --- |
| AntiCheat | An anti-cheat folder or file in the install folder (EasyAntiCheat, BattlEye, Riot Vanguard, nProtect GameGuard, XIGNCODE, PunkBuster, EQU8, FACEIT, ACE, Wellbia, HackShield, Denuvo Anti-Cheat), or PCGamingWiki's Middleware `anticheat` field is set | No |
| Online | PCGamingWiki's `Network/Multiplayer` `online play` is true, limited or hackable | No |
| Unknown | No PCGamingWiki page, or it does not say whether online play exists | No |
| Safe | PCGamingWiki page with no anti-cheat and no online play, and nothing found in the folder | Yes |

The folder scan goes three levels deep, stops at 6,000 entries, matches names
only at word starts (a `bigfile...ancientvanguard` DLC pack must not count) and
is cached per folder. A page without any network section counts as single
player, because PCGamingWiki leaves it out for those games.

`GameProfile.InjectOverlay` overrides it: Auto (`null`), On (`true`, only after
the user accepts a warning naming the reason) or Off (`false`). The desktop
app's game details have the "Overlay inside the game" card for it.
`--inject-check` prints the verdict for every installed game.

## Stage 1: DirectX 11 (built)

- `native/overlay/src/overlay.cpp`: x64 DLL. A start thread creates the shared
  section, gets the DXGI swap chain vtable from a WARP device on a hidden
  window, and hooks `Present`, `Present1` and `ResizeBuffers` with MinHook.
  The first swap chain of at least 640x360 that belongs to a D3D11 device is
  used; a D3D12 one sets the state to Unsupported and nothing more happens.
  Drawing runs inside `__try`, so a fault turns the overlay off instead of
  crashing the game. Static CRT; imports only d3d11, D3DCompiler_47, kernel32,
  user32 and imm32.
- Layout and sizes follow the window overlay: FPS large, rows from the chosen
  metrics, frame-time graph, corner, horizontal or vertical, size (relative to a
  1080-pixel-high frame) and background. Segoe UI from the Windows fonts folder.
- `Core/Performance/InGameOverlay.cs`: injection (64-bit only), the shared
  section writer (sequence counter, heartbeat; the DLL stops drawing when the
  heartbeat is 3 s old) and status. The DLL creates the section, so the game's
  own (non-admin) process owns it and the admin app opens it.
- `UI/PerfOverlayWindow.cs`: every 250 ms, when the overlay is on for a game
  whose API is DX11, `Config.InGameOverlay` is on (default) and
  `InjectionSafety.Allowed` says yes, it injects once per process and writes
  the frame. While the DLL is drawing, the window overlay is made transparent;
  if the DLL refuses (not D3D11, error, no start within 10 s) that process keeps
  the window overlay.
- Tested on `dx11_host.exe` (flip model, 1280x720): loaded, 1,450 frames drawn
  in 9 s, captured frame shows the overlay. Not yet tested on a real game.

## DirectX 12 (built)

- Same DLL and hooks. A D3D12 swap chain does not return its command queue from
  `GetDevice` (E_NOINTERFACE, checked), only the device, so the DLL also hooks
  `ID3D12CommandQueue::ExecuteCommandLists` (vtable slot 10, from a WARP device
  created only when d3d12.dll is already loaded) and uses the last direct queue
  of the same device. Per back buffer: an allocator, an RTV and a fence value;
  one command list; barriers PRESENT to RENDER_TARGET and back; a 64-slot
  shader-visible heap for ImGui textures. `ResizeBuffers` waits for the queue
  and drops the buffer references.
- Tested on `overlay_host.exe --api dx12` (flip discard, 3 buffers): 1,115
  frames drawn in 7 s, captured frame shows the overlay.

## Vulkan (built)

- `native/overlay/src/vk_layer.cpp` builds `ZerkVkLayer64.dll`, an explicit
  layer (`VK_LAYER_ZERKSENSE5_overlay`, manifest `ZerkVkLayer64.json`,
  interface version 2). It intercepts instance and device creation,
  `vkGetDeviceQueue(2)` (to know each queue's family), swap chain creation
  (adds colour-attachment usage) and `vkQueuePresentKHR`, where it records a
  render pass over the swap chain image (load, draw, store, layout stays
  PRESENT_SRC), submits it waiting on the game's present semaphores and
  presents waiting on its own. Command buffers it allocates get the loader's
  dispatch pointer. Drawing runs inside `__try`.
- Nothing is injected: the Vulkan loader loads the layer when the game starts,
  and only for listed games. `Core/Performance/VulkanLayer.cs` keeps
  `%LOCALAPPDATA%ZerkSense5ulkangames.json` (game key to exe path) and
  writes `vk_loader_settings.json` beside it, registered under
  `HKCUSOFTWAREKhronosVulkanLoaderSettings`. That file has one settings
  object whose `app_keys` are the exact exe paths of allowed games (plus the
  on-disk spelling), turning the layer on with `control: on` and keeping every
  other layer with `unordered_layer_location`. Every other program sees no
  settings and never loads the layer (checked with `VK_LOADER_DEBUG=layer`).
  The loader ignores this for games that run as administrator. With no allowed
  games, or the setting off, the file and registry value are removed.
- A game joins the list the first time it is detected while allowed (or when
  its per-game setting changes), so the overlay appears from its next launch.
  The loader compares `app_keys` with the process's own module path
  (GetModuleFileName, case-sensitive), which can differ from the path the
  detector reports, so each game keeps every path seen: the detector's and the
  running process's main module path (games.json holds a list per game).
- While the in-game overlay is drawing, the overlay window is hidden, not made
  transparent: any window on top of a fullscreen game stops Windows from
  presenting the game directly, which turns off G-Sync/FreeSync in fullscreen
  mode (tearing with V-Sync off, uneven pacing). Games that only get the window
  overlay still have that limit; the setting text says so.
- Tested on `overlay_host.exe --api vulkan` (loader 1.4.357 from the NVIDIA
  driver): the loader enabled the layer from the settings file, 1,332 frames
  drawn in 8 s, captured frame shows the overlay.

## Couch Mode menu in-game (built)

- `UI/InGameHost.cs` (app) keeps the DLL or layer attached to a running,
  allowed game whether or not the performance panel is on: it detects the API
  itself (`GraphicsApiDetector.Detect(pid)`), writes every 250 ms (performance
  frame or a hidden one, plus the menu) and reports `Ready` to Couch Mode in
  `HubStatus.InGameOverlay`.
- The shared section is version 2: `dllApi` (the API the DLL or layer is
  actually drawing with) and a menu block (title, subtitle, up to 10 items with
  header/danger flags, selected index, button hint).
- `UI/Hub/InGameMenu.cs` (Couch Mode process) holds the menu: back to game,
  performance overlay, close game, open Couch Mode, restart, shut down;
  destructive items need a second press. Create + Options / View + Menu during
  a game opens it in-game when the game is ready, otherwise the window
  overlay. Couch Mode's pad input stays active while it is open and every
  change is sent as `overlay.menu`; the app writes it to the section.
- The DLL and layer draw it as a 540 px (at 1080p) panel on the right, and move
  a right-side performance panel left of it. While it is open they hook
  `XInputGetState` and `XInputGetStateEx` in whichever xinput DLLs the game has
  loaded and return an idle pad (packet number kept), so XInput games do not
  react to menu presses. Games that read the controller through raw HID,
  GameInput or Steam Input still see the presses.
- Tested in `overlay_host.exe` (`--menu` on `--inject-test`/`--vulkan-test`)
  for DX11, DX12 and Vulkan. The XInput block and the whole flow with a real
  game and controller are not tested yet.

## API detection fix

NVIDIA's Vulkan driver (`nvoglv64.dll`) loads dxgi, d3d12 and D3D12Core into
every Vulkan program, so Vulkan games were reported as DX12. Red Dead
Redemption 2 in Vulkan also loads the system d3d11 and d3d9. A loaded vendor
Vulkan driver (nvoglv64, amdvlk, igvk) plus vulkan-1.dll now means Vulkan
whatever else is loaded; DXVK and VKD3D-Proton still read as "DX11/DX12 on VK"
from their own d3d11/d3d12 in the game folder. Checked with `--api` on a
running RDR2 (Vulkan).

## Per-game setting

Desktop: the "Overlay inside the game" card in a game's panel, always shown.
Couch Mode: "Overlay inside the game" on the game page and in the game's
options menu (Auto, On, Off; On for a game that is not cleared asks for
confirmation with the reason). Both update the Vulkan list.

## Not built yet

- D3D9: `IDirect3DDevice9::Present`/`EndScene`. OpenGL: `wglSwapBuffers`.
- x86 games: a 32-bit build of the DLL and layer, and a 32-bit injection path.
- Blocking raw HID, GameInput and Steam Input reads while the menu is open.

## Phases

1. DX11, x64 (done).
2. DX12 (done).
3. Vulkan (done); OpenGL.
4. D3D9 and x86 games.
5. Couch Mode overlay in-game with input blocking.

Each phase is tested on a game per API and alongside the Steam, Discord and
RTSS overlays, since they hook the same functions.

## Risks

- A hook bug crashes the game. Every hook calls the original first when the
  overlay is off and catches its own faults.
- Anti-cheat added in a patch after the check ran: the check runs again at every
  launch, not only once.
- The PCGamingWiki data can be wrong or stale. Unknown games are never injected
  without the user's explicit, warned choice.
