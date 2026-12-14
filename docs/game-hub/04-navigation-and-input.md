# 4. Navigation, focus and input

All **Proposed**.

## Input sources

| Source | How it is read | Notes |
| --- | --- | --- |
| Bluetooth DualSense | `BridgeService.RawInput` (core) -> nav events over IPC (Option B) or in-process | already parsed by the bridge; no second HID handle |
| Xbox / XInput pads | `XInputGetState` poll at 120 Hz on a BelowNormal thread, `xinput1_4.dll` | only while the hub is foreground |
| Other pads (DS4 wired, Switch Pro, 8BitDo, generic HID) | Windows.Gaming.Input `RawGameController` / `Gamepad` via WinRT projection (available in `net8.0-windows10.0.19041`) | needs a TFM change; decision for Phase 4. Fallback: XInput only |
| Keyboard | WPF `KeyDown` | arrows, Enter, Esc, Tab, Q/E, letters |
| Mouse | WPF hover/click/wheel, right-click context menus | |

### Duplicate input

The virtual controller the bridge creates is visible to every API above:

- Xbox 360 mode: an XInput slot.
- DualSense / DS4 mode: a USB HID gamepad seen by Windows.Gaming.Input.

Rules:

1. The BT DualSense is read only through the bridge.
2. The virtual device is excluded by identity: the core publishes the virtual
   device's VID/PID and instance path (from `UsbDescriptors` and the usbip
   attach), and for XInput the slot that appeared at attach time (compare slot
   connection before and after `PlugIn`). Those are ignored by the hub.
3. HidHide already hides the physical BT pad from other apps; the hub process
   is not on HidHide's allowlist, so it cannot see it twice.
4. If the identity cannot be established (attach still in progress), the hub
   ignores all non-bridge pads for 2 s after a mode switch.

## Navigation events

Every source is reduced to the same events:

`Up, Down, Left, Right, Accept, Back, Secondary (Y/Triangle), Tertiary
(X/Square), Menu (Start/Options), View (Back/Create), TabLeft (LB/L1),
TabRight (RB/R1), PageUp (LT/L2), PageDown (RT/R2), QuickMenu (Guide/PS),
LetterJump (RS click), Scroll(axis)`.

- D-pad and left stick map to directions. Stick: deadzone 0.35 radial,
  direction = dominant axis with 30° hysteresis.
- Repeat: first repeat after 380 ms, then every 90 ms, accelerating to 45 ms
  after 1.5 s held. Triggers (L2/R2) as page keys with the same repeat.
- Right stick: smooth scroll for long text and the details page.

## Focus engine

WPF's `KeyboardNavigation` directional mode is not predictable for grids,
rails and overlays. A small focus engine replaces it in the hub:

- Focusable elements carry `Hub.Focusable="True"` and optional
  `Hub.FocusGroup` (rail id, grid id).
- Moving in a direction:
  1. If the current group handles the direction (grid row/column math,
     rail index), use that.
  2. Otherwise pick the candidate in the target half-plane with the smallest
     score `primaryDistance + 2 * orthogonalDistance`, considering only
     elements in the same `FocusScopeHost`, then parent scopes.
  3. Entering a group restores that group's last focused index (rails keep
     their own memory; moving down from a wide hero button enters a rail at its
     remembered item, not the geometrically nearest).
- Scroll into view: the focused element is kept between 20% and 80% of the
  viewport; rails scroll so the focused tile sits at a fixed column (second
  slot), like console shelves.
- Virtualised lists: focus is held by data index, not by container. When the
  container for the index is not realised, the list scrolls first, then
  focuses.
- Focus restore: every screen saves `(screen, scope, group, dataKey)` on leave
  and restores it on return, including after a game exits (saved in
  `Config.HubFocusMemory` before launch).
- Async content never steals focus: items added or reordered keep the focused
  data key; if it disappeared, focus moves to the nearest index in the same
  group. Only user input and explicit navigation calls move focus.

### Mouse

- Hover highlights but does not move logical focus until the mouse moves more
  than 8 px total and the last input was from the mouse. Clicks always act.
- Last-input mode switches between Pad, Keyboard and Mouse; the cursor hides
  after 2 s of pad input and reappears on mouse movement.
- Right click opens the same context actions as Menu on a pad.

## Glyphs

- Glyph sets: PlayStation, Xbox, Generic, Keyboard. Chosen from the last input
  source: BT DualSense or a Sony VID -> PlayStation; XInput / Microsoft VID ->
  Xbox; other pads -> Generic (or a user override); keyboard -> key caps.
- Glyphs are vector paths in `HubTheme.xaml` drawn by us (no trademarked art
  files bundled; shapes are generic: cross, circle, square, triangle, letters
  A/B/X/Y in circles).
- Prompt bar updates within one frame of the input mode switch.

## Text entry

- Physical keyboard: normal `TextBox`.
- Controller: `OnScreenKeyboard` sheet with QWERTY, numbers/symbols page,
  Space (Y), Backspace (X), Shift (L3), cursor with L1/R1, Done (Start). Search
  boxes show suggestions above the keyboard.
- The Windows touch keyboard is not used (inconsistent with a controller and
  unavailable in some configurations).

## Disconnects

- Controller disconnect: focus stays; a toast says which controller left.
  Input from any remaining source continues.
- Reconnect: no focus change, glyphs update.
- No input source at all: the hub keeps the keyboard and mouse working; it
  never blocks on a controller.

## Quick menu trigger

- New `BindingAction.ToggleQuickMenu` in `InputMapper`, default binding PS
  button short press when the hub is enabled (only if the user has not already
  bound PS). The mapper raises an event the way `PerfOverlayToggled` works;
  the game sees the PS button only if `PassThrough` is set.
- For Xbox pads: Guide is reserved by Windows/Game Bar; default chord is
  View + Menu held 0.5 s, configurable.
- Keyboard: configurable hotkey, default Ctrl+Alt+Z (the existing game-info
  overlay moves into the menu's Current game section).

## Validation per screen

For every screen and sheet, before the phase is done:

- Every interactive element reachable with D-pad only, keyboard only, mouse
  only.
- Back always returns to the previous scope; Back at the top level opens
  nothing destructive.
- Focus survives: artwork arrival, library rescan, controller disconnect, game
  launch and exit, window resize, DPI change.
- Screenshots via `--demo --snapshots` at 1280x720, 1920x1080, 2560x1440,
  3440x1440, 3840x2160 at 100%, 125%, 150%, 200% DPI.
