# ScreenShift

**Switch monitor setups with one key, and get a mouse cursor that finally moves between differently-scaled screens the way you'd expect.**

![Windows 11](https://img.shields.io/badge/Windows-11-0078D4?logo=windows11&logoColor=white)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![License: MIT](https://img.shields.io/badge/license-MIT-green)

ScreenShift is a small Windows 11 tray app that saves your display layouts as profiles, switches between them with hotkeys,
and protects you from the "black screen after switching" problem. It arranges your screens and sets the graphics driver's
color output in one place, turns HDR on only while you play, tunes the HDR picture and G-SYNC per screen, controls your monitors' brightness and inputs, and helps
prevent OLED burn-in. Its headline feature is **DPI-aware cursor alignment**.

![Cursor alignment: Windows on its own vs ScreenShift](docs/cursor-alignment-diagram.svg)

---

## ⭐ The highlight: cursor alignment

Put a **27" 4K screen at 150 %** next to a **27" 1440p screen at 100 %**. Both are physically the same size and both "look like"
2560 × 1440, so the cursor should glide straight across. It doesn't, because Windows lines screens up in **raw pixels**:

- The 4K edge is 2160 px tall but the 1440p edge is only 1440 px, so part of the edge is a **wall** and the cursor gets stuck.
- Where it does cross, it keeps the same *pixel row*, so it lands **at the wrong height** on the other screen.
- Windows 11's own "Ease cursor movement between displays" helps a little, but its results are inconsistent.

ScreenShift watches for the moment the cursor leaves a screen and places it at the **matching spot** on the next one:
top to top, middle to middle, bottom to bottom, in both directions, along the whole edge.

Measured on a real 4K @ 150 % + 1440p @ 100 % setup (1440p offset 314 px down, moving right from the 4K):

| Cursor leaves the 4K at | Windows 11 alone lands at | ScreenShift lands at | Exact matching spot |
|---|---|---|---|
| y = 100 (near the top) | 371 | **381** | 381 |
| y = 2000 (Windows' dead zone) | 1696 | **1648** | 1648 |

![Cursor alignment page](docs/cursor-alignment.png)

**Two alignment styles**

| Style | Best for |
|---|---|
| **Edge to edge** (default) | Screens of the same physical size (e.g. 27" 4K + 27" 1440p). The full edge of one maps onto the full edge of the other. No dead zones. |
| **Match scaling** (top, centered or bottom) | Screens of different physical sizes. Moves the same real distance using each screen's scale factor. |

**It stays out of the way**
- Games and apps that lock the cursor (`ClipCursor`) are detected and left alone.
- The hot path (cursor staying on one screen) is two integer compares: no system calls, no allocations.
- The hook runs on its own thread, so the UI or a display switch never makes the mouse stutter.
- If Windows ever drops the hook (it does this to slow hooks), a watchdog reinstalls it.
- Optional hotkey to turn it on or off.

---

## Display profiles with hotkeys

Set your screens up once in Windows Settings (which screens are on, resolution, refresh rate, HDR, position), press
**Save as profile**, and give it a shortcut. Repeat for each setup: desk, OLED gaming, TV, and so on.

![Display profiles](docs/profiles.png)

- One hotkey per profile, plus an optional **Cycle through profiles** hotkey.
- Remembers **HDR on/off** per monitor.
- Profiles survive reboots and driver updates (see below).
- **⋯ > Update with current layout** to re-save a profile after tweaking it.
- Saves the **driver's color output** (bit depth, RGB/YCbCr, full/limited) with the layout.
- Per profile, from its **⋯** menu: a **sound output** to switch to, **taskbar** shown or auto-hidden, and
  **apply automatically when exactly its screens are plugged in** (turn the TV on and the TV profile is applied).
- A small drawing of each profile's arrangement, so you can tell them apart at a glance.
- **Settings > Back up profiles** saves profiles and games to a file and restores them on another PC.

## Arrange displays

![Arrange displays](docs/layout.png)

Every connected screen on one page, including the ones that are off. Drag screens to match your desk (they snap edge to
edge like in Windows), then click one to change it:

- **On or off**, and which one is the **main display**
- **Resolution, refresh rate, orientation and scale**
- **HDR**
- **Color output, set in the graphics driver** like its control panel does: **8/10/12-bit**, **RGB or YCbCr 4:4:4/4:2:2/4:2:0**,
  **full or limited range**, or let the driver pick. NVIDIA (NVAPI) and AMD (ADL) are supported. For other GPUs the page
  shows what Windows reports the screen is getting.

Nothing changes until you press **Apply**, and then it's one switch with the usual "keep these settings?" countdown: if a
screen comes up black, wait and everything (including scale and color) goes back. **Identify** puts each screen's number
on the screen itself. **Save as profile** keeps the whole setup behind one shortcut.

## Games & HDR

![Games & HDR](docs/games-hdr.png)

HDR on the Windows desktop often looks washed out, but games look much better with it. With **Turn HDR on for games**,
the desktop stays in SDR and HDR turns on only while a game runs, then off again when you quit.

- **Adds games by itself:** an app that runs fullscreen with a 3D renderer for a few seconds is added to the list.
  Browsers, video players and calls are never added. You can also add a running app or pick an .exe.
- HDR turns on as the game starts, before its first frame, so the game sees HDR from the start.
- Per game: HDR on or off, and **a display profile to switch to** while it runs (e.g. the OLED only), with your previous
  profile restored afterwards.
- Choose which screens get HDR, or let it follow the screen the game is on.
- **HDR right now:** one switch and shortcut for Windows' "Use HDR" on every HDR screen, for a movie or a game that isn't in the list.

## HDR tuning

![HDR tuning](docs/hdr-tuning.png)

Fixes the HDR picture on Windows, separately for every HDR screen. It installs an HDR color profile of the same kind the
Windows HDR Calibration app makes, so the graphics card applies it to everything and nothing is injected into games. It
builds on the profile you already use and puts that one back when you turn it off.

- **Fix the washed-out desktop:** Windows shows normal content in HDR mode with a curve that lifts the shadows. Gamma 2.2
  or 2.4 brings them back down. It pauses while a game from your list runs, because it would darken HDR games too.
- **Brightness of normal content:** Windows' "SDR content brightness", in nits.
- **Measure the screen:** three test pictures with real HDR brightness find the darkest level, the brightest highlight and
  the brightest full screen. Windows passes these limits on to games.
- **Squeeze highlights that are too bright,** for games that ignore the screen's limit.
- **Picture sliders:** brightness, contrast, shadows, highlights, saturation, temperature and tint.

This works on the finished picture. [RenoDX](https://github.com/clshortfuse/renodx) changes the shaders inside a game and can
fix things there that no display setting can. They can be used together.

## G-SYNC & VRR

![G-SYNC & VRR](docs/gsync-vrr.png)

- **Per screen (NVIDIA):** variable refresh on or off, frame doubling (LFC) on or off, and the lowest refresh rate to use. The
  page shows the range and the frame rate at which doubling starts.
- **All games (NVIDIA):** G-SYNC mode, V-Sync and a frame rate limit, with one button for the usual recommended combination.
- **Windows:** variable refresh for older games and optimizations for windowed games. These work with every graphics card.
- **Hidden NVIDIA driver settings:** when frame doubling starts, flicker smoothing, pointer refreshes and more. They're
  undocumented, need admin rights for the moment they're written, and take effect after a driver or PC restart. Only values
  your driver knows are shown, and **Undo all** restores what was there before.

What the hidden settings do was worked out by [Orbmu2k](https://github.com/Orbmu2k/NvidiaGsyncTweaks) and u/PykeFeed. ScreenShift
has its own implementation and leaves out the riskier ones.

## Monitor controls

![Monitor controls](docs/monitor-controls.png)

**Brightness, contrast and input** of each monitor, changed in the monitor itself over the video cable (DDC/CI), so you
don't have to dig through its on-screen menu. Brightness sliders are in the tray flyout too. Switching the input shows
your console or laptop on that screen. TVs and laptop panels usually don't support DDC/CI.

## Black-screen protection

The reason this app exists: other switchers sometimes left an OLED black or crashed the PC. ScreenShift is defensive:

- **Won't switch if a monitor in the profile is off or unplugged.** You get a message and nothing changes.
- **Does nothing if the layout is already active,** so the screen doesn't blank and re-sync for no reason.
- **Remaps graphics adapter IDs.** Windows gives the GPU a new internal ID on every reboot and driver update. Applying a stale one is a classic cause of failed or black switches.
- **Validates with Windows before applying,** and falls back to Windows' own known-good timings if the saved ones are rejected.
- **Verifies every screen came on** afterwards.
- **"Keep these display settings?"** prompt with a countdown. If you see nothing, do nothing: it reverts by itself.
- **Emergency hotkey** (default `Ctrl + Alt + Shift + Home`) turns on every connected display.

## OLED care

![OLED care](docs/oled-care.png)

**Black out when idle.** After a timeout you choose (1 minute to 1 hour), ScreenShift covers the screens you pick with
pure black, so OLED pixels are fully off. Move the mouse or press a key and they're back instantly. It doesn't turn the
monitor off or change the display mode, so the screen keeps its signal: no re-sync, no HDR flicker, no black-screen risk.

- **Pick the screens:** black out only your OLED and leave the other screens alone. Screens are recognised by hardware ID, so the choice survives profile switches.
- **Waits while you're watching or playing:** skips fullscreen games and videos and anything playing sound. Game controller input counts as activity, so it won't black out mid-game.
- **Shortcuts:** one to black out right now (press it again or move the mouse to wake), one to turn the idle timer on or off.
- **Never steals focus:** the black layer can't be activated, so the app you were using stays in front.

**Fix colored edges on text,** mainly for older OLED panels. Windows' ClearType expects red, green and blue stripes side by side,
which those panels don't have, so letters get colored edges. If you don't see any, you don't need this. One switch smooths text without color (or with less of it), only on the screens you pick,
and can make letters a little stronger. Turning it off puts the old settings back. Apps have to be restarted to pick it up.

**Taskbar auto-hide on a shortcut.** A taskbar that's always on screen is the classic OLED burn-in. Flip Windows' own
"Automatically hide the taskbar" setting from the OLED care page, the tray, a hotkey or per profile. Or turn off
**Show the taskbar on all screens** to keep it only on the main display, so an OLED next to it never shows one.

**Blank screensaver.** One switch sets Windows' screensaver to Blank with the timeout you choose (and whether to ask for
your password on resume). Turning it off puts back the screensaver you had before.

**Turn screens off.** Put every screen to sleep right now, set when Windows turns them off by itself, or let the idle
black-out turn the screens off instead of covering them with black.

## Lives in the tray

**Left-click** the tray icon for a Windows 11-style flyout: switch profiles, quick tiles for HDR, game HDR, HDR
tuning, the OLED text fix, cursor alignment, idle black-out, the blank screensaver and the taskbar, brightness sliders, and black out or turn off the screens.

**Right-click** for a menu with the same things in a list (shortcuts shown next to each one; arrow keys work).
**Double-click** opens the main window.

<img src="docs/tray-flyout.png" alt="Tray flyout" width="360"> <img src="docs/tray-menu.png" alt="Tray menu" width="366">

![Settings](docs/settings.png)

## Updates built in

ScreenShift checks this repo's [Releases](../../releases) once a day. When there's a new version you get a notice on screen,
in the tray flyout and in **Settings > Updates**. Click **Install update** and it:

1. downloads the release zip from GitHub,
2. verifies it against GitHub's SHA-256 checksum and checks that the exe is the expected version,
3. closes, swaps in the new files and starts again. Your profiles and settings are kept.

Nothing is installed until you click. If anything goes wrong mid-update, the old files are restored and the old version
restarts. You can turn the daily check off and use **Check for updates** whenever you like.

---

## Install

1. Install the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64) if you don't have it.
2. Download `ScreenShift-*-win-x64.zip` from [Releases](../../releases), unzip it anywhere, and run `ScreenShift.exe`.
3. Optional: in ScreenShift > Settings, turn on **Start with Windows**.

Notes:
- Runs as a normal user, no installer. Admin rights are only asked for if you change a hidden NVIDIA driver setting. The only network access is the update check (see below), which you can turn off.
- Before deleting ScreenShift, turn off HDR tuning and the OLED text fix and use **Undo all** on the G-SYNC page, so Windows goes back to your own settings.
- The exe isn't code-signed, so Windows SmartScreen may show "Windows protected your PC" the first time.
  Choose **More info > Run anyway**.
- Windows 11 hides new tray icons behind the **^** arrow. To pin it: Settings > Personalization > Taskbar >
  Other system tray icons > ScreenShift.

## Quick start

1. Arrange your screens in Windows Settings > Display.
2. In ScreenShift, press **Save as profile**.
3. Click the shortcut box on the profile and press a key combo (Backspace clears it).
4. Repeat for every setup, then close the window. ScreenShift keeps running in the tray.

---

## How it works

**Display switching** uses the Windows CCD API (`QueryDisplayConfig` / `SetDisplayConfig`), the same one the
Settings app uses. A profile stores the raw path and mode arrays plus, for each monitor and adapter, its stable
device path. On apply, ScreenShift:

1. maps saved adapter IDs to the current ones by device path (and connector IDs by monitor device path),
2. refuses if any monitor isn't connected,
3. skips if the layout already matches,
4. validates (`SDC_VALIDATE`), then applies; if that fails, retries with topology only so Windows picks the modes,
5. checks the result, then restores HDR state per monitor.

**Cursor alignment** is a low-level mouse hook (`WH_MOUSE_LL`) on a dedicated thread with its own message loop.
The process is Per-Monitor-V2 DPI aware, so all coordinates are physical pixels. When a move would leave the current
screen, ScreenShift finds the neighbouring screen(s) on that edge, maps the position along the edge (proportionally,
or by scale factor), calls `SetCursorPos` and swallows the original move. The layout cache refreshes on
`WM_DISPLAYCHANGE`.

**Resource use** (measured on Windows 11, idle in the tray): about 6–9 MB working set and 0 ms CPU over 10 s.
Windows are created once and then hidden and reused, because WPF leaks a few OS handles every time a window is
destroyed. Opening the settings window or the flyout repeatedly keeps memory and handle counts flat.

**Storage:** settings and profiles are in `%APPDATA%\ScreenShift\settings.json`. Writes are atomic
(temp file, then replace) with a backup kept, so a crash can't corrupt your profiles. `log.txt` in the same folder
records every switch, which helps when something goes wrong.

## Build from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
dotnet publish -c Release -o publish
```

The UI is WPF with the built-in Windows 11 (Fluent) theme. There are no NuGet dependencies.

## Command line

For Stream Deck buttons, Steam or Playnite launch scripts and desktop shortcuts. If ScreenShift is already running, the
command is handed to it and done at once.

| Command | What it does |
|---|---|
| `--apply "<profile>"` | Apply a profile by name (or its number in the list). |
| `--cycle` | Apply the next profile. |
| `--hdr on\|off\|toggle` | Windows' "Use HDR" on every HDR screen. |
| `--game-hdr on\|off\|toggle` | Turn HDR on for games. |
| `--brightness <0-100> ["<screen>"]` | Monitor brightness over DDC/CI, for every screen or the one whose name contains `<screen>`. |
| `--taskbar on\|off\|toggle` | Taskbar auto-hide. |
| `--screensaver on\|off\|toggle` | The blank screensaver. |
| `--hdr-tuning on\|off\|toggle` | HDR tuning on every HDR screen. |
| `--oled-text on\|off\|toggle` | The OLED text fix. |
| `--blackout` | Black out now (again to wake). |
| `--screens-off` | Turn the screens off until you move the mouse. |
| `--emergency` | Turn on every connected display. |

Other options:

| Option | What it does |
|---|---|
| `--tray` | Start hidden in the tray. |
| `--selftest` | Checks the cursor, HDR and G-SYNC maths and lists every connected display, including ones that are off, with its scale, modes, driver color output and DDC/CI values. Changes nothing. Writes `%APPDATA%\ScreenShift\selftest.txt`. |
| `--update-dryrun` | Checks GitHub for a newer release, downloads and verifies it, but doesn't install. Writes `%APPDATA%\ScreenShift\update-dryrun.txt`. |
| `--make-solo-profile <targetId> "<name>"` | Creates a profile with only that display on (target IDs come from `--selftest`), then switches back. Your screens blank briefly. Close the running ScreenShift first. |

## Limitations

- Windows doesn't let normal apps move the cursor while an **app running as administrator** (Task Manager etc.) has focus, so normal Windows behaviour applies there.
- Windows 11 only (it may work on Windows 10, but that's untested).
- Driver color output works with NVIDIA and AMD graphics. Intel doesn't offer a public way to set it, so on Intel the page only shows what the screen is getting.
- Game HDR: a few games read the HDR state only when they first start. If one opens in SDR the first time, restart it once.
- HDR tuning can't tell HDR games from the desktop: one setting applies to everything on the screen. Games are only recognised if they're in the Games & HDR list.
- G-SYNC settings per screen and the hidden driver settings are NVIDIA only. A driver update can remove or change the hidden ones.
- The OLED text fix covers apps that use Windows' text settings. Some apps draw text their own way, and older ones share one setting for the whole PC.
- Virtual display drivers (from VR, streaming, or Android-emulator software) are a common source of display-switching trouble in general. If you don't use them, disabling them in Device Manager can help.

## License

[MIT](LICENSE)
