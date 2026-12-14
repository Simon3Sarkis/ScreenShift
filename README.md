# ScreenShift

**Switch monitor setups with one key, play in HDR without a washed-out desktop, and move the mouse between
differently-scaled screens without it getting stuck.**

![Windows 11](https://img.shields.io/badge/Windows-11-0078D4?logo=windows11&logoColor=white)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
[![Latest release](https://img.shields.io/github/v/release/Simon3Sarkis/ScreenShift?label=release)](../../releases/latest)
![License: MIT](https://img.shields.io/badge/license-MIT-green)

A small Windows 11 tray app for PCs with more than one screen, or with one good HDR or OLED screen.

![Display profiles](docs/profiles.png)

## Install

1. Install the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64).
2. Download the zip from the [latest release](../../releases/latest), unzip it anywhere and run `ScreenShift.exe`.
3. Arrange your screens, press **Save as profile**, click the shortcut box and press a key combo.

No installer, and it runs as a normal user. The exe isn't code-signed, so Windows may warn you the first time: choose
**More info > Run anyway**. New versions show up in **Settings > Updates** and install with one click.

## What it does

| Page | What it's for |
|---|---|
| [**Display profiles**](#display-profiles) | One shortcut per setup: desk, OLED gaming, TV |
| [**Arrange displays**](#display-profiles) | Every screen, mode, scale and driver color setting on one page |
| [**Cursor alignment**](#cursor-alignment) | The mouse crosses between screens at the right height |
| [**Games & HDR**](#hdr) | HDR on only while you play |
| [**HDR tuning**](#hdr) | Fixes the washed-out HDR desktop and tunes the picture per screen |
| [**G-SYNC & VRR**](#g-sync--vrr) | Variable refresh settings per screen |
| [**OLED care**](#oled-care-and-monitor-controls) | Black-out, screensaver and taskbar options against burn-in |
| [**Monitor controls**](#oled-care-and-monitor-controls) | Brightness, contrast and input without the monitor's own menu |

### Display profiles

A profile saves which screens are on, their position, resolution, refresh rate, HDR and color output. It can also
switch the sound output, hide the taskbar, or apply itself when its screens are plugged in.

<table>
<tr>
<td width="50%"><img src="docs/layout.png" alt="Arrange displays"></td>
<td width="50%"><img src="docs/cursor-alignment.png" alt="Cursor alignment"></td>
</tr>
<tr>
<td><b>Arrange displays:</b> drag screens into place and set everything, including 8/10/12-bit, RGB/YCbCr and full/limited range on NVIDIA and AMD.</td>
<td><b>Cursor alignment:</b> on or off with one switch, and it leaves games that lock the cursor alone.</td>
</tr>
</table>

**Protection against black screens:** it refuses to switch if a monitor is missing, checks the result, and goes back by
itself unless you confirm. `Ctrl + Alt + Shift + Home` turns every screen on.

### Cursor alignment

Put a 27" 4K screen at 150 % next to a 27" 1440p screen at 100 %. They look the same size, but Windows lines them up in raw
pixels, so the cursor gets stuck on part of the edge and lands at the wrong height everywhere else. ScreenShift moves it to
the matching spot.

![Windows on its own compared with ScreenShift](docs/cursor-alignment-diagram.svg)

### HDR

<table>
<tr>
<td width="50%"><img src="docs/hdr-tuning.png" alt="HDR tuning"></td>
<td width="50%"><img src="docs/games-hdr.png" alt="Games and HDR"></td>
</tr>
<tr>
<td><b>HDR tuning:</b> corrects the gamma of normal content (Gamma 2.2, 2.4 or BT.1886), fixes raised black floors, measures brightness limits (2%/10% window + near-black check), shows a live EOTF curve, supports presets, A/B compare, SDR wide-gamut sRGB clamping, and auto-pauses for games and fullscreen HDR video.</td>
<td><b>Games &amp; HDR:</b> the desktop stays in SDR and HDR turns on when a game starts. Games are added automatically or imported from Steam/Epic, and each can have its own display profile and HDR preset.</td>
</tr>
</table>

HDR tuning uses a Windows HDR color profile, so nothing is injected into games, and your old profile comes back when you turn
it off. It works on the finished picture. [RenoDX](https://github.com/clshortfuse/renodx) changes a game's own shaders and can fix
more there; the two work together.

### G-SYNC & VRR

<img src="docs/gsync-vrr.png" alt="G-SYNC and VRR" width="640">

- **Per screen (NVIDIA):** variable refresh on or off, frame doubling (LFC), and the lowest refresh rate.
- **All games:** G-SYNC mode, V-Sync and a frame rate limit (NVIDIA), plus Windows' own VRR switches for any graphics card.
- **Hidden NVIDIA driver settings:** when frame doubling starts, flicker smoothing and more. They're undocumented and little
  tested, and need admin rights and a driver or PC restart. **Undo all** puts the old values back.

What the hidden settings do was worked out by [Orbmu2k](https://github.com/Orbmu2k/NvidiaGsyncTweaks) and u/PykeFeed. ScreenShift
has its own implementation.

### OLED care and monitor controls

<table>
<tr>
<td width="50%"><img src="docs/oled-care.png" alt="OLED care"></td>
<td width="50%"><img src="docs/monitor-controls.png" alt="Monitor controls"></td>
</tr>
<tr>
<td><b>OLED care:</b> blacks out (or dims) the screens you pick when you're idle, but not during games or videos. Also a blank screensaver, taskbar and desktop-icon hiding, and a Live OLED Text Tuner (QD-OLED / WOLED / BGR presets, gamma &amp; contrast, Firefox helper, live DirectWrite readback).</td>
<td><b>Monitor controls:</b> sent over the video cable (DDC/CI). Most monitors support it, TVs and laptop screens usually don't.</td>
</tr>
</table>

### In the tray

Left-click for quick tiles and brightness, right-click for a menu, double-click for the window.

<img src="docs/tray-flyout.png" alt="Tray flyout" height="460"> <img src="docs/tray-menu.png" alt="Tray menu" height="460">

## Command line

For Stream Deck, Steam, Playnite and shortcuts. The running app does it at once.

```
ScreenShift.exe --apply "LG OLED only"
```

<details>
<summary><b>All commands</b></summary>

| Command | What it does |
|---|---|
| `--apply "<profile>"` | Apply a profile by name or number |
| `--cycle` | Apply the next profile |
| `--hdr on\|off\|toggle` | HDR on every HDR screen |
| `--game-hdr on\|off\|toggle` | HDR only while games run |
| `--hdr-tuning on\|off\|toggle` | HDR tuning on every HDR screen |
| `--hdr-preset "<name>"` | Apply a built-in or saved HDR look preset |
| `--hdr-gamma on\|off\|toggle` | Pause or resume the HDR desktop gamma curve (handy for HDR movies) |
| `--sdr-white <80-480>` | Windows SDR content brightness (in nits) on active HDR screens |
| `--oled-text on\|off\|toggle` | The OLED text fix |
| `--brightness <0-100> ["<screen>"]` | Monitor brightness, for all screens or one |
| `--taskbar on\|off\|toggle` | Taskbar auto-hide |
| `--screensaver on\|off\|toggle` | The blank screensaver |
| `--blackout` | Black out now, again to wake |
| `--screens-off` | Turn the screens off until you move the mouse |
| `--emergency` | Turn on every connected screen |
| `--tray` | Start hidden in the tray |
| `--selftest` | Write a report about your screens to `%APPDATA%\ScreenShift\selftest.txt`. Changes nothing |
| `--update-dryrun` | Download and check the newest release without installing it |
| `--make-solo-profile <targetId> "<name>"` | Make a profile with only that screen on (IDs are in the self-test report). Close ScreenShift first; the screens blank briefly |

</details>

## Good to know

- **Removing it:** turn off HDR tuning and the OLED text fix and use **Undo all** on the G-SYNC page first, so Windows goes back to
  your own settings. Then delete the folder.
- **Apps running as administrator:** Windows blocks cursor alignment while one has focus.
- **HDR tuning** applies to everything on the screen. The desktop gamma fix pauses automatically for games in the Games & HDR list and fullscreen video players.
- **A game that opens in SDR** the first time may need one restart to notice HDR.
- **Driver color output** can be set on NVIDIA and AMD. On Intel the page only shows it.
- **Privacy:** the only network access is the update check, once a day, which you can turn off.

<details>
<summary><b>How it works</b></summary>

- **Switching** uses the Windows CCD API, like the Settings app. Saved graphics adapter and monitor IDs are matched again by device
  path, because Windows changes them after reboots and driver updates. Each switch is validated first and checked afterwards.
- **Cursor alignment** is a low-level mouse hook on its own thread. While the cursor stays on one screen it costs two integer
  compares. In the tray the app uses about 25 MB of memory and well under 1 % CPU.
- **HDR tuning** writes an ICC profile with Microsoft's `MHC2` tag: brightness limits, a color matrix and a 4096-step curve that
  the graphics card applies to the HDR signal.
- **Settings** are in `%APPDATA%\ScreenShift\settings.json`, with a backup. `log.txt` next to it records every switch.
- **Updates** are checked against GitHub's SHA-256 checksum, and the old version is put back if anything goes wrong.

</details>

<details>
<summary><b>Build from source</b></summary>

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). WPF, no NuGet packages.

```bash
dotnet publish -c Release -o publish
```

</details>

## License

[MIT](LICENSE)
