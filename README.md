<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/vantage-lockup-dark.png">
  <img src="docs/assets/vantage-lockup.png" width="340" alt="Vantage Display Manager" />
</picture>

### Display profiles for Windows 11 that stay put.

Save a whole display setup (layout, resolution, refresh rate, HDR, color depth, scaling)
and switch back to it from a click, a hotkey or a script.
Each switch is checked afterwards and undone if it didn't take.

<br />

[![CI](https://github.com/inakizamores/vantagedisplaymanager/actions/workflows/ci.yml/badge.svg)](https://github.com/inakizamores/vantagedisplaymanager/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/inakizamores/vantagedisplaymanager?include_prereleases&label=release&color=1E86F0)](https://github.com/inakizamores/vantagedisplaymanager/releases)
[![Downloads](https://img.shields.io/github/downloads/inakizamores/vantagedisplaymanager/total?color=1E86F0)](https://github.com/inakizamores/vantagedisplaymanager/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-3A2FB8.svg)](LICENSE)
![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11-0078D4)
![.NET](https://img.shields.io/badge/.NET-8.0-512BD4)

<br />

<img src="docs/assets/screenshot-main.png" width="760" alt="The Vantage main window: displays with brightness sliders, and saved display profiles as cards" />

**[⬇ Download](https://github.com/inakizamores/vantagedisplaymanager/releases)** ·
[Quick start](#quick-start) ·
[CLI](#cli) ·
[How it works](#how-it-works) ·
[Roadmap](#roadmap)

</div>

---

## Why Vantage

HeliosDisplayManagement and DisplayMagician were the first tools to do display profiles on
Windows, and they also showed where it goes wrong: profiles that break after a driver update,
switches that hang for 30 seconds, monitors that lose their identity when replugged. Vantage
started from a [close reading of those codebases](docs/BLUEPRINT.md), keeping what worked and
designing around what didn't.

The name comes from the logo: two displays angled toward one seat, and that view saved so you
can get back to it.

## What it does today

| | |
|---|---|
| **Display profiles** | Saves layout, resolution, refresh rate, rotation, primary display, per-monitor scaling, HDR state, SDR white level and GPU output color depth, and puts it all back in one checked transition |
| **Checked switching, automatic undo** | Every change is validated, applied, then read back from Windows and compared. If something important didn't take, your previous setup comes back on its own, with no confirmation dialog or countdown |
| **Preset editor** | Build variants like "Ultra Wide", "Cinema" or "Racing HDR" from dropdowns filled with the modes your driver really offers, without going through Windows Settings |
| **Layout editor** | Drag displays into place, as in Windows Settings, with edge snapping. The result goes through the same checked engine |
| **Brightness from the tray** | A brightness slider for every screen, on its card and in the tray menu. External monitors use DDC/CI, a laptop panel uses Windows' own control, and a screen in HDR uses Windows' SDR content brightness, since most monitors ignore DDC/CI there. However fast you drag, the monitor only gets the latest value |
| **Input switching per profile** | A profile can set each monitor's brightness and switch its input (HDMI, DisplayPort, USB-C) when it's applied. Monitors the profile switches off get their input switched first, so one profile can hand shared monitors to another computer and keep the rest |
| **Switched-off monitors come back** | A monitor that another profile or Win+P switched off is still plugged in, and Vantage knows that. Profiles that need it stay available ("Switches on DELL U2720Q"), and applying one turns it back on, even if it moved to another port. A profile is only unavailable when a monitor is unplugged, powered down or showing another input, and its card names that monitor |
| **AV receivers keep their audio** | To Windows, a receiver used for HDMI audio is a screen, and switching that screen off cuts the sound. Vantage spots a receiver with nothing behind it, keeps it on and out of every profile, and parks it at a corner of the desktop the cursor can't reach. A real TV behind the receiver is handled like any monitor, and one switch in Settings turns this off |
| **Archive folders** | Moving desks for a while? Put a whole setup's profiles in a named folder, and restore them (hotkeys and shortcuts included) when you're back |
| **Global hotkeys** | Give any profile a key combination. It works anywhere, even with Vantage only in the tray |
| **Start menu shortcuts** | Turn any preset into a Start menu or desktop shortcut with its own monitor-layout icon, or an icon you pick. Opening it switches displays without opening the app. The launched process lives about 35 ms, because it finishes before WPF is ever loaded |
| **HDR and color depth** | Uses the Windows 11 24H2 HDR API, with a fallback for older builds, and sets output bit depth per profile through the GPU's own API (10 bpc for HDR, 8 bpc for SDR), so colors don't wash out from a depth left over from the other mode |
| **Profiles that last** | Monitors are identified by EDID serial, plus the port they're on when a vendor gives identical panels the same serial. Profiles keep working across reboots, driver updates, port swaps and hybrid-GPU adapter changes |
| **Data outside the app** | Profiles and settings are plain JSON in `Documents\Vantage Display Manager`. They survive uninstalling, move to a new PC as one folder, and can sync with OneDrive |
| **Windows 11 look** | The real OS window frame and caption buttons, Mica, dark and light themes, and your accent colors from Personalization |
| **Lives in the tray** | Starts fast, can start quietly at sign-in ("Start with Windows"), and keeps profiles a right-click away. Idle in the tray it uses no CPU and about 20 MB of working set |
| **Updates itself** | Checks its GitHub releases at launch, shows you the release notes, then downloads and restarts. Profiles, shortcuts and settings live outside the install folder, so updates never touch them |
| **Tested engine** | The engine's tests run over display states recorded from real hardware, in CI on every push |
| **Scriptable** | The `vantagectl` CLI covers everything the app does, with JSON output and exit codes you can check |

## Install

**[⬇ Download the latest release](https://github.com/inakizamores/vantagedisplaymanager/releases)**

| File | For |
|---|---|
| `Vantage-Setup.exe` | **Recommended.** Installs for your user only (no admin), adds a Start menu shortcut, and updates cleanly |
| `Vantage-<version>-win-x64-portable.zip` | No install: unzip anywhere and run `Vantage.exe`. Everything is included, so .NET isn't needed |
| `Vantage-<version>-win-x64-lite.zip` | A small download if you already have the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) |

> **SmartScreen:** the binaries aren't code-signed yet, so Windows may show "Windows protected
> your PC" the first time. Click **More info → Run anyway**, and check the SHA-256 against
> `checksums.txt` if you want to be sure. Signing is in progress; see the
> [code signing policy](#code-signing-policy).

**Requirements:** Windows 10 20H2 or later (Windows 11 recommended, since the HDR features use
the 24H2 APIs when they're there). x64. Never needs administrator rights. Color-depth control
needs an NVIDIA GPU for now (AMD and Intel are planned); everything else works on any GPU.
Monitor brightness and input switching need a monitor with DDC/CI switched on. Most have it,
though some ship with it off in their menu.

## Quick start

1. Arrange your displays the way you like, in the **Arrange** editor or in Windows Settings.
2. Type a name and press **Save current setup**.
3. Want variants with another resolution, refresh rate or HDR? **New preset…** builds them
   from dropdowns. HDR presets set 10 bpc output and SDR presets 8 bpc.
4. Switch from the app, the tray menu, a **hotkey** (keyboard button on each profile card), a
   **Start menu shortcut** (pin button on each profile card) or a script. Every switch is
   checked, and one that fails is undone.
5. Setup changed since you saved it? The **overwrite** button on a profile card updates it to
   what you have now.
6. Want a profile to set brightness or switch a monitor's input as well? Use the **Monitor
   settings** button (sun icon) on its card. See [Monitor settings](#monitor-settings).

<div align="center">
<table>
<tr>
<td align="center" width="50%">
<img src="docs/assets/screenshot-layout.png" width="430" alt="The Arrange displays editor, with two displays being dragged into position" />
<br /><sub><b>Arrange:</b> drag displays, snap to edges, apply through the checked engine</sub>
</td>
<td align="center" width="50%">
<img src="docs/assets/screenshot-preset.png" width="350" alt="The New preset dialog, with resolution and refresh rate dropdowns per display" />
<br /><sub><b>New preset:</b> only modes your driver really offers</sub>
</td>
</tr>
</table>
</div>

### Monitor settings

<div align="center">
<table>
<tr>
<td align="center" width="50%">
<img src="docs/assets/screenshot-tray.png" width="330" alt="The tray menu: profiles, then a brightness slider for each screen" />
<br /><sub><b>Tray:</b> profiles, then a brightness slider per screen</sub>
</td>
<td align="center" width="50%">
<img src="docs/assets/screenshot-monitor-settings.png" width="400" alt="The Monitor settings dialog, with a brightness and an input to switch to for each monitor of a profile" />
<br /><sub><b>Monitor settings:</b> brightness and input, sent when the profile is applied</sub>
</td>
</tr>
</table>
</div>

Brightness and input switching talk to the monitor itself over **DDC/CI**, the same channel
its own buttons use. There are no drivers to install and no admin rights involved. For each
monitor, a profile can carry:

- **Brightness**, sent each time the profile is applied. It's the monitor's own backlight, so
  a "Night" profile can dim everything at once.
- **An input to switch to**, such as HDMI 1, DisplayPort 2 or USB-C, from the list the
  monitor reports. Monitors the profile switches off get their input switched *before* they
  leave the desktop, while Windows can still reach them, and only once Windows has accepted the
  new layout. That's how one profile hands three monitors to a Mac on the same desk and keeps
  two for Windows, while its twin profile switches them back.

A monitor that doesn't take a setting never fails the profile; you get a warning naming it.
If a monitor shows no slider, turn **DDC/CI** on in its on-screen menu, and connect it
directly rather than through a dock, KVM or adapter, which often block it. A monitor that
stops answering is left alone so it can't hang Vantage. **Ask monitors again** on the
**Brightness sliders** tile in Settings tries every monitor again, and turning that setting off stops Vantage from talking to monitors except
for a profile's monitor settings. Some monitors, LG UltraGear among them, switch inputs through
a vendor command Windows can't send, though brightness still works on them.

### Start menu shortcuts

The pin button on a profile card turns that preset into a real Windows shortcut. Choose the
Start menu, the desktop or both. The icon defaults to the preset's monitor-layout thumbnail,
rendered as a full multi-resolution `.ico`, and you can point it at any image, `.ico` or
program instead.

Start menu shortcuts go in the root of All apps, next to your other apps, rather than in a
folder you have to expand (there's a checkbox if you'd rather group them). Type the preset's
name into Start, press Enter, and your displays switch. Nothing opens. The shortcut runs

```text
Vantage.exe --apply <profile id>
```

which goes one of two ways. If Vantage is already in the tray, the new process passes the
request over a named pipe and exits, and the running instance, which already has the display
service loaded, does the switch. If nothing is running, the new process applies the profile
itself and exits.

Both cases are decided in `Program.Main` **before any WPF type is touched**. Creating the WPF
`Application` and merging the theme dictionaries costs about 90 ms, which a process that never
draws anything has no reason to pay. Measured on the installed build:

| Path | Time |
|---|---|
| Handover to a running instance (whole process lifetime) | ~36 ms |
| Named-pipe round trip alone | ~3 ms |
| Cold start, no instance running, up to finding the profile | ~166 ms |

Everything is per-user, and no shortcut ever needs administrator rights.

Deleting a profile removes its shortcuts and generated icon, and uninstalling Vantage removes
them all instead of leaving dead entries in the Start menu.

Shortcuts also keep working for as long as Vantage is installed. A `.lnk` stores an absolute
path, so an update, a move or a reinstall somewhere else would normally break all of them.
Vantage points them back at itself from Velopack's after-install and after-update hooks, and
again at each launch for moves those hooks don't see. Repairs happen **in place**, so a shortcut
you pinned to Start stays pinned and keeps its icon. A shortcut you delete yourself stays
deleted.

### Updating

Vantage checks its [GitHub releases](https://github.com/inakizamores/vantagedisplaymanager/releases)
in the background at launch. Nothing pops up: the Updates card at the top of **Settings** shows
*Check now*, and *Update* once there's a new version. Choosing it shows that version's release
notes, then downloads with a progress bar and restarts into the new build. Open the card for
the startup check and **What's new**, one line per change for the last three releases.

<div align="center">
<img src="docs/assets/screenshot-settings.png" width="640" alt="Settings: the Updates card opened on What's new, above a grid of setting tiles" />
<br /><sub><b>Settings:</b> Updates and What's new on top, then one tile per setting</sub>
</div>

Updates are **delta downloads**. Going from one release to the next transfers only the files
that changed, usually a couple of MB instead of the ~75 MB full package. The full package is
published too, and a copy that can't use the delta, or is coming from an older version, falls
back to it.

The release workflow takes the release notes from [CHANGELOG.md](CHANGELOG.md) and puts them in
the update package, so the app shows the same notes as the release page without calling the
GitHub API.

Nothing of yours lives in the install folder. Profiles, settings and shortcut icons are in
`Documents\Vantage Display Manager`, and the after-update hook points preset shortcuts at the
new build. Vantage won't update in the middle of a display change. The portable build isn't
managed by Velopack, so it says so and links to the releases page instead.

### CLI

```text
vantagectl list                  Show connected displays and their full state
vantagectl capture <name>        Save the current configuration as a profile
vantagectl apply <name>          Apply a profile (validated + verified + auto-revert)
vantagectl active                Which profile matches right now?
vantagectl profiles              List profiles with active/available status
vantagectl delete <name>         Delete a profile
vantagectl archive <name> --to <folder>
                                 Move a profile (or --all) into an archive folder
vantagectl archived              Archive folders and what is in them
vantagectl restore <folder>[/<name>]
                                 Bring back a whole folder, or one profile
vantagectl hdr on|off [n]        Toggle HDR on all capable displays, or one
vantagectl brightness [n|all] [0-100]
                                 Show brightness, or set it (DDC/CI; SDR content level in HDR)
vantagectl input <n> [input]     Show a monitor's inputs, or switch (hdmi1, dp2, usbc, 0x11…)
vantagectl modes [n]             Supported resolutions/refresh rates per display
vantagectl variant …             Create a preset variant of the current setup
vantagectl snapshot              Full state dump (diagnostics / test fixtures)
```

Add `--json` to `list`, `profiles`, `active`, `archived` or `brightness` for output a script
can read. `list` also shows monitors that are connected but switched off, marked `[off]`.

`Vantage.exe` itself takes three switches (plus `--help`), which the shortcuts and the
sign-in entry use:

```text
Vantage.exe --apply <profile id or name>   Switch to a profile and exit, no window
Vantage.exe --tray                         Start in the tray only (no window)
Vantage.exe --update                       Check GitHub, download, install, relaunch
```

`--update` exits 0 when it updated, 1 when already current, 2 for a copy the setup program
didn't install, and 3 on failure.

## How it works

The engine uses the Windows CCD API (`QueryDisplayConfig` / `SetDisplayConfig`), with a
normalized, versioned profile format on top.

- **Identity.** Monitors are keyed by EDID vendor, product and serial, read from the PnP
  registry, with the instance ID as a fallback. A serial is only as unique as the vendor made
  it, and identical panels of one model often share one, so ids are worked out across the
  whole set of displays, and the ones that collide get their GPU connector added. Only
  colliding ids change, so a machine that never had a collision keeps the ids it had. Older
  profiles are re-keyed when they load, and matching pairs profile displays with live ones
  strictly one to one. Adapter LUIDs change every boot, so they're mapped again by adapter
  device path when a profile is applied.
- **Matching.** "Is this profile active?" compares field by field with explicit tolerances
  (59.94 Hz ≈ 60 Hz), never raw structs. A mismatch tells you *what* differs.
- **Applying.** Validate (`SDC_VALIDATE`), apply, wait for Windows to settle (with a deadline),
  then set DPI, HDR, color depth and SDR white per display, reading each back. Finally the
  whole state is captured again and compared, and a hard failure rolls back. When the same
  displays stay on, the topology replay is skipped and the modes change in one staged desktop
  transition.
- **Switched-off monitors.** A capture also asks Windows for every *available* target that
  isn't active, so a monitor that's plugged in but off counts as present. Applying replays the
  saved topology, which switches it on. If the monitor moved to another connector on the same
  GPU, the replay is pointed at where it is now, and if two monitors would claim one connector
  the move is dropped instead of guessed.
- **Monitor controls.** DDC/CI goes through Windows' monitor configuration API (`dxva2`). Every
  call runs on one worker thread, one at a time, with a time limit. Slider moves are merged
  into the newest value and sent at most every 100 ms. A monitor that hangs is dropped for the
  session without holding up the others, and a crash marker skips a monitor that took the app
  down. HDR screens use the SDR white level, and laptop panels use WMI.
- **Vendor APIs.** A small source-only NVAPI binding covers what Windows can't (output color
  depth), and it only loads when the NVIDIA driver is there.
- **Your data.** Plain JSON in `Documents\Vantage Display Manager`. It survives reinstalls, and
  copying that one folder moves it to a new PC.

The full design, along with the research into DisplayMagician, Helios, Monitorian,
twinkle-tray, HDRTray and others that shaped it, is in [docs/BLUEPRINT.md](docs/BLUEPRINT.md)
and [docs/research/](docs/research/).

## Building from source

```bash
git clone https://github.com/inakizamores/vantagedisplaymanager.git
cd vantagedisplaymanager
dotnet build Vantage.sln
dotnet test
```

Needs the .NET 8 SDK. `src/Vantage.App` is the WPF app, `src/Vantage.Cli` the CLI,
`src/Vantage.Core` the engine, `src/Vantage.Interop` the hand-written Win32/CCD/NVAPI layer,
and `tests/` the engine tests. Pushing a `v*` tag builds and publishes a release
(see [CONTRIBUTING.md](CONTRIBUTING.md)).

## Brand

<img src="docs/assets/vantage-mark-512.png" width="72" align="left" hspace="4" vspace="6" alt="" />

The mark is two display panels angled inward, seen from above. The gap between them is where
you sit, the vantage point. At 16 px it still reads as a V, which matters for an app that
spends most of its time in the tray.

<br clear="left" />

| | |
|---|---|
| Tile gradient | `#3A2FB8` → `#1E86F0` |
| Active panel | `#5CE1FF` |
| Idle panel | `#FFFFFF` |

[`docs/assets/vantage-mark.svg`](docs/assets/vantage-mark.svg) is the vector original. Every
raster asset (the multi-resolution `.ico`, the README lockups, the release banner, the social
card and the 493×58 installer splash) is generated from one geometry definition. Icons at
32 px and below use a variant drawn for that size instead of a shrunk copy, because the cyan
panel loses its contrast against the tile once it's only a couple of pixels wide:

```powershell
pwsh build/make-branding.ps1
```

## Roadmap

**Next up**
- **Per-app automation:** "when this game launches, 240 Hz and HDR on; back when it exits",
  driven by process events (no launcher catalogs, no polling)

**Then**
- Time and event triggers: sunrise and sunset, dock and undock, resume from sleep
- Audio device switching per profile
- More monitor controls per profile over DDC/CI: contrast, color presets, volume
- A winget package (`winget install vantage`) and code signing, which ends the SmartScreen warning

**Later**
- NVIDIA Surround / AMD Eyefinity spanning. This comes last on purpose: it's the biggest source
  of crashes in the existing tools, so it only ships with full validate, verify and rollback
- AMD (ADLX) and Intel (IGCL) color-depth support
- Saving and restoring window layouts, and wallpaper per profile
- ARM64 builds

**Shipped so far** (see the [changelog](CHANGELOG.md)): the checked profile engine with
automatic rollback (0.1), preset editor, hotkeys, layout editor, layout thumbnails and engine
tests (0.2), per-profile GPU color depth and profile overwrite (0.3), the rebrand and generated
assets (0.4), Start menu preset shortcuts, in-app updates and an apply engine without blind
waits (0.6), crash logging, tray failure notifications, live theme switching and first-run and
settings polish (1.0), archive folders (1.1), AV receivers kept on for audio (1.2), and
brightness sliders, per-profile input switching and switched-off monitors switched back on (1.3).

## Credits

Vantage builds on the work of these open-source projects:
[HeliosDisplayManagement](https://github.com/falahati/HeliosDisplayManagement) ·
[DisplayMagician](https://github.com/terrymacdonald/DisplayMagician) ·
[Monitorian](https://github.com/emoacht/Monitorian) ·
[twinkle-tray](https://github.com/xanderfrangos/twinkle-tray) ·
[HDRTray](https://github.com/res2k/HDRTray) ·
[AutoActions](https://github.com/Codectory/AutoActions) ·
[LittleBigMouse](https://github.com/mgth/LittleBigMouse) ·
[SetDPI](https://github.com/imniko/SetDPI) ·
[WPF-UI](https://github.com/lepoco/wpfui) ·
[H.NotifyIcon](https://github.com/HavenDV/H.NotifyIcon)

## License

[MIT](LICENSE) © 2026 Iñaki Zamores
