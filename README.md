<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/vantage-lockup-dark.png">
  <img src="docs/assets/vantage-lockup.png" width="340" alt="Vantage Display Manager" />
</picture>

### Display profiles for Windows 11 that actually stick.

Save a complete display setup — layout, resolution, refresh rate, HDR, color depth, scaling —
and switch back to it in one click, one hotkey, or one scripted command.
Every switch is verified, and reverts itself if it fails.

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

Tools like HeliosDisplayManagement and DisplayMagician pioneered display profiles on Windows —
and taught everyone the failure modes: profiles that break after every driver update, switches
that hang for 30 seconds, monitors that lose their identity when replugged. Vantage was
designed from a [deep study of those codebases](docs/BLUEPRINT.md) to keep the good ideas and
engineer out the quirks.

The name is the idea: two displays angled toward one seat, and everything about that view saved
as a thing you can return to.

## What it does today

| | |
|---|---|
| 🖥️ **Display profiles** | Capture layout, resolution, refresh rate, rotation, primary display, per-monitor scaling, HDR state, SDR white level, and GPU output color depth — re-apply it all in one verified transition |
| ✅ **Verified switching, automatic recovery** | Every change is validated first, applied, then read back from Windows and confirmed. Hard failures restore your previous setup automatically — no confirmations, no countdowns, no black-screen strandings |
| 🎛️ **Preset editor** | Build "Ultra Wide", "Cinema", "Racing HDR" variants from dropdowns validated against your driver's real mode list — no round-trip through Windows Settings |
| 🧭 **Layout editor** | Drag displays to rearrange them, Windows Settings style, with edge snapping — applied through the verified engine |
| 🔆 **Brightness, one right-click away** | A brightness slider for every screen, on its card and in the tray menu: DDC/CI for external monitors, Windows' own control for a laptop panel, and Windows' SDR content brightness while a screen is in HDR, where most monitors ignore DDC/CI. Drag as fast as you like — the monitor only ever gets the newest value |
| 🔀 **Input switching per profile** | A profile can set each monitor's brightness and switch its input (HDMI, DisplayPort, USB-C) when it's applied — including monitors it switches off, which get their input switched first, so one profile can hand shared monitors to another computer and take the rest back |
| 🔌 **Switched-off monitors come back** | A monitor that another profile or Win+P switched off is still plugged in, and Vantage knows it: profiles that need it stay available ("Switches on DELL U2720Q") and applying one turns it back on, even after a move to another port. Only a monitor that's unplugged, powered down or showing another input makes a profile unavailable — and the card says which |
| 🔊 **AV receivers keep their audio** | A receiver used for HDMI audio is a screen to Windows, and switching that screen off takes the sound with it. Vantage recognizes one with nothing plugged into it, keeps it out of every profile and switched on, and parks it at a corner of the desktop the cursor can't reach. A real TV behind the receiver is managed like any monitor; one switch in Settings turns it all off |
| 🗂️ **Archive folders** | Changing desks for a while? Move a whole setup's profiles into a named folder and restore them — hotkeys and shortcuts included — when it comes back |
| ⌨️ **Global hotkeys** | Assign a key combo to any profile; works system-wide even when Vantage runs tray-only |
| 📌 **Start menu shortcuts** | Turn any preset into a Start menu (or desktop) shortcut carrying its own monitor-layout icon — or one you pick. Opening it switches displays without opening the app: the launched process lives about 35 ms, because the fast paths run before WPF is ever loaded |
| 🎨 **HDR + color depth done right** | Windows 11 24H2 HDR API with legacy fallback, and output bpc pinned per profile via the GPU's own API (10 bpc for HDR, strictly 8 bpc for SDR) — no more washed-out colors from depth stuck between modes |
| 🧬 **Profiles that survive** | Monitors identified by EDID serial, and by the port they're plugged into when a vendor gives identical panels the same serial — profiles survive reboots, driver updates, port swaps, and hybrid-GPU adapter shuffles |
| 💾 **Reinstall-proof data** | Profiles and settings are plain JSON in `Documents\Vantage Display Manager` — survive uninstalls, copy to a new PC as one folder, ride along with OneDrive |
| 🪟 **Native Windows 11** | Real OS window frame and caption buttons, Mica, dark/light theme, and your exact accent palette from Personalization |
| 🫥 **Tray-first** | Instant start, quiet sign-in launch ("Start with Windows"), profiles one right-click away |
| 🔄 **Updates itself** | Checks its own GitHub releases quietly at launch, shows you the release notes, then downloads and restarts. Profiles, shortcuts and settings live outside the install folder, so an update never touches them |
| 🧪 **Tested engine** | Engine test suite runs over display-state fixtures recorded from real hardware, in CI on every push |
| ⌨️ **Fully scriptable** | The `vantagectl` CLI mirrors everything, with JSON output and meaningful exit codes |

## Install

**[⬇ Download the latest release](https://github.com/inakizamores/vantagedisplaymanager/releases)**

| File | For |
|---|---|
| `Vantage-Setup.exe` | **Recommended.** Installs per-user (no admin), Start Menu shortcut, updates cleanly |
| `Vantage-<version>-win-x64-portable.zip` | No install: unzip anywhere and run `Vantage.exe`. Fully self-contained — no .NET required |
| `Vantage-<version>-win-x64-lite.zip` | Small download if you already have the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) |

> **SmartScreen note:** binaries are not yet code-signed, so Windows may show
> "Windows protected your PC" on first run. Click **More info → Run anyway**, and verify the
> SHA-256 against `checksums.txt` if in doubt. Signing is in progress — see the
> [code signing policy](#code-signing-policy).

**Requirements:** Windows 10 20H2+ (Windows 11 recommended — HDR features use the 24H2 APIs
when available). x64. No administrator rights needed, ever. Color-depth control currently
requires an NVIDIA GPU (AMD/Intel planned); everything else works on any GPU. Monitor
brightness and input switching need a monitor with DDC/CI switched on (most have it; some ship
with it off in their menu).

## Quick start

1. Arrange your displays the way you like (the **Arrange** editor or Windows Settings — either works).
2. Type a name → **Save current setup**.
3. Want variants (different resolution, refresh, or HDR)? **New preset…** builds them from
   dropdowns — HDR presets automatically pin 10 bpc output, SDR presets pin 8 bpc.
4. Switch from the app, the tray menu, a **hotkey** (keyboard button on each profile card), a
   **Start menu shortcut** (pin button on each profile card), or a script. Every apply is
   verified; failures revert automatically.
5. Setup drifted? The **overwrite** button on any profile card re-syncs it to your current
   setup in one click.
6. Want a profile to set brightness or switch a monitor's input too? The **Monitor settings**
   button (sun icon) on its card picks them per monitor — see [Monitor settings](#monitor-settings).

<div align="center">
<table>
<tr>
<td align="center" width="50%">
<img src="docs/assets/screenshot-layout.png" width="430" alt="The Arrange displays editor, with two displays being dragged into position" />
<br /><sub><b>Arrange</b> — drag displays, snap to edges, applied through the verified engine</sub>
</td>
<td align="center" width="50%">
<img src="docs/assets/screenshot-preset.png" width="350" alt="The New preset dialog, with resolution and refresh rate dropdowns per display" />
<br /><sub><b>New preset</b> — modes validated against your driver's real mode list</sub>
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
<br /><sub><b>Tray</b> — profiles, then a brightness slider per screen</sub>
</td>
<td align="center" width="50%">
<img src="docs/assets/screenshot-monitor-settings.png" width="400" alt="The Monitor settings dialog, with a brightness and an input to switch to for each monitor of a profile" />
<br /><sub><b>Monitor settings</b> — brightness and input, sent when the profile is applied</sub>
</td>
</tr>
</table>
</div>

Brightness and input switching talk to the monitor itself over **DDC/CI**, the same channel
its own buttons use. No drivers, no admin rights. Each profile can carry, per monitor:

- **Brightness** — sent each time the profile is applied (the monitor's own backlight, so a
  "Night" profile can dim everything at once).
- **Switch input** — HDMI 1, DisplayPort 2, USB-C… listed from what the monitor reports.
  Monitors the profile switches off get their input switched *before* they leave the desktop,
  while Windows can still reach them. That is how one profile hands three monitors to a Mac on
  the same desk and keeps two for Windows; its twin profile switches them back.

A monitor that doesn't take a setting never fails the profile: you get a warning naming it.
If a monitor shows no slider, turn **DDC/CI** on in its own on-screen menu, and connect it
directly rather than through a dock, KVM or adapter, which often block it. A monitor that
stops answering is left alone so it can't hang Vantage; **Settings → Brightness sliders →
Retry** asks again, and turning that setting off keeps Vantage from talking to monitors except
for a profile's monitor settings. Some monitors, LG UltraGear among them, switch inputs through a vendor command
Windows can't send; brightness still works on them.

### Start menu shortcuts

The pin button on any profile card turns that preset into a real Windows shortcut. Choose the
Start menu, the desktop, or both; the icon defaults to the preset's own monitor-layout
thumbnail, rendered as a full multi-resolution `.ico`, and you can point it at any image,
`.ico`, or program instead.

Start menu shortcuts land in the All apps root, listed alongside your other apps — not inside a
folder you have to expand (there's a checkbox if you'd rather group them). Typing the preset's
name into Start and pressing Enter switches your displays. Nothing opens: the shortcut runs

```text
Vantage.exe --apply <profile id>
```

which takes one of two paths. If Vantage is already in the tray, the launched process hands the
request over a named pipe and exits — the warm instance already has the display service loaded,
so it does the switch. If nothing is running, the profile is applied head-on and the process
exits.

Both paths are decided in `Program.Main` **before any WPF type is touched**, which is the whole
trick: constructing the WPF `Application` and merging the theme dictionaries costs ~90 ms, and
a process that will never draw anything shouldn't pay it. Measured on the installed build:

| Path | Time |
|---|---|
| Handover to a running instance (whole process lifetime) | ~36 ms |
| Named-pipe round trip alone | ~3 ms |
| Cold start, no instance running, up to profile resolution | ~166 ms |

Everything is per-user; no shortcut ever needs administrator rights.

Deleting a profile takes its shortcuts and generated icon with it, and uninstalling Vantage
removes them all rather than leaving dead entries in the Start menu.

Shortcuts are also kept working for the life of the install. A `.lnk` records an absolute path,
so an update, a move, or a reinstall elsewhere would normally break every one of them; Vantage
re-points them at itself from Velopack's after-install and after-update hooks, and again on each
launch for moves those hooks don't see. Repairs happen **in place**, so a shortcut you pinned to
Start stays pinned and keeps its icon. One thing that is never undone: a shortcut you delete
yourself stays deleted.

### Updating

Vantage checks its own [GitHub releases](https://github.com/inakizamores/vantagedisplaymanager/releases)
in the background at launch. Nothing interrupts you — the card at the bottom of **Settings**
simply changes from *Check for updates* to *Update* when there's something new. Choosing it shows
that version's release notes, then downloads with a progress bar and restarts into the new build.

Updates are **delta downloads**: moving from one release to the next transfers only the files
that actually changed, typically a couple of MB rather than the ~75 MB full package. The full
package is published alongside it, so a client that can't apply a delta — or is coming from an
older version — falls back to it automatically.

Release notes are extracted from [CHANGELOG.md](CHANGELOG.md) by the release workflow and embedded
in the update package, so the app shows exactly what the release page shows, without calling the
GitHub API.

Nothing you own lives in the install folder — profiles, settings and shortcut icons are in
`Documents\Vantage Display Manager`, and preset shortcuts are re-pointed at the new build by the
after-update hook. An update is refused while a display change is in flight rather than swapping
the app out mid-switch. The portable build isn't managed by Velopack, so it says so and links you
to the releases page instead.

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

Add `--json` to `list`, `profiles`, `active`, `archived`, or `brightness` for machine-readable
output. `list` also shows monitors that are connected but switched off, marked `[off]`.

`Vantage.exe` itself takes three switches (plus `--help`), the ones shortcuts and the
sign-in entry use:

```text
Vantage.exe --apply <profile id or name>   Switch to a profile and exit, no window
Vantage.exe --tray                         Start in the tray only (no window)
Vantage.exe --update                       Check GitHub, download, install, relaunch
```

`--update` exits 0 when it updated, 1 when already current, 2 for a copy the setup program
didn't install, and 3 on failure.

## How it works

The engine is built on the Windows CCD API (`QueryDisplayConfig` / `SetDisplayConfig`) with a
normalized, versioned profile schema on top:

- **Identity** — monitors are keyed by EDID vendor + product + serial read from the PnP
  registry, with instance-ID fallback. Because a serial is only as unique as the vendor made
  it — identical panels of one model often share one — ids are resolved across the whole
  display set, and the ones that collide get the GPU connector they're attached to appended.
  Only colliding ids change, so a machine that never had a collision keeps exactly the ids it
  had. Profiles written before this are re-keyed on load, and matching pairs profile displays
  to live ones strictly one-to-one. Adapter LUIDs (which change every boot) are re-mapped by
  adapter device path at apply time.
- **Matching** — "is this profile active?" is a per-field semantic comparison with explicit
  tolerances (59.94 Hz ≈ 60 Hz), never a raw struct comparison. A mismatch tells you *what*
  differs.
- **Applying** — validate (`SDC_VALIDATE`) → apply → settle with deadline → per-display
  DPI/HDR/color-depth/SDR-white with verify-by-re-query → final re-capture and match →
  automatic rollback on hard failure. When the same displays stay active, the topology replay
  is skipped and modes are reconciled in a single staged desktop transition.
- **Switched-off monitors** — capture also asks Windows for every *available* target that isn't
  active, so a monitor that is plugged in but off counts as present. Applying replays the saved
  topology, which switches it on; if it has moved to another connector of the same GPU, the
  replay is re-targeted to where it is now, and the whole move is dropped rather than guessed
  when two monitors would claim one connector.
- **Monitor controls** — DDC/CI through Windows' monitor configuration API (`dxva2`), every
  call serialized on one worker thread with a per-call time limit. Slider writes coalesce to the
  newest value, spaced 100 ms apart. A hung monitor is abandoned for the session without
  stalling the others, and a crash marker skips a monitor that took the app down. HDR screens
  use the SDR white level; laptop panels use WMI.
- **Vendor APIs** — a minimal source-only NVAPI binding covers what Windows can't (output
  color depth), loaded only when the NVIDIA driver is present.
- **Your data** — plain JSON in `Documents\Vantage Display Manager`; survives reinstalls,
  moves to a new PC by copying one folder.

The full design — including the research on DisplayMagician, Helios, Monitorian, twinkle-tray,
HDRTray, and friends that informed it — lives in [docs/BLUEPRINT.md](docs/BLUEPRINT.md) and
[docs/research/](docs/research/).

## Building from source

```bash
git clone https://github.com/inakizamores/vantagedisplaymanager.git
cd vantagedisplaymanager
dotnet build Vantage.sln
dotnet test
```

Requires the .NET 8 SDK. `src/Vantage.App` is the WPF app, `src/Vantage.Cli` the CLI,
`src/Vantage.Core` the engine, `src/Vantage.Interop` the hand-written Win32/CCD/NVAPI layer,
`tests/` the engine test suite. Releases ship automatically when a `v*` tag is pushed
(see [CONTRIBUTING.md](CONTRIBUTING.md)).

## Brand

<img src="docs/assets/vantage-mark-512.png" width="72" align="left" hspace="4" vspace="6" alt="" />

The mark is two display panels angled inward as if seen from above. The gap between them is
where you sit — the vantage point. It resolves to a legible V at 16 px, which is where a
tray-first app spends most of its life.

<br clear="left" />

| | |
|---|---|
| Tile gradient | `#3A2FB8` → `#1E86F0` |
| Active panel | `#5CE1FF` |
| Idle panel | `#FFFFFF` |

[`docs/assets/vantage-mark.svg`](docs/assets/vantage-mark.svg) is the vector source of truth.
Every raster asset — the multi-resolution `.ico`, the README lockups, the release banner, the
social card, and the 493×58 installer splash — is generated from one geometry definition.
Icons at or below 32 px use a purpose-drawn variant of the mark rather than a shrunk copy of
it, because the cyan panel loses its contrast against the tile once it is a couple of pixels
wide:

```powershell
pwsh build/make-branding.ps1
```

## Roadmap

**Next up**
- 🎯 **Per-app automation** — "when this game launches: 240 Hz + HDR on; revert when it
  exits" via process events (no launcher catalogs, no polling)

**Then**
- ⏰ Time & event triggers — sunrise/sunset, dock/undock, resume from sleep
- 🔊 Audio device switching per profile
- 🌡️ More monitor controls per profile — contrast, color presets, volume (DDC/CI)
- 📦 winget package (`winget install vantage`) and code signing (kills the SmartScreen warning)

**Later**
- 🕹️ NVIDIA Surround / AMD Eyefinity spanning — deliberately last: it's the #1 crash source
  in every incumbent, so it only ships with the full validate/verify/rollback treatment
- 🎨 AMD (ADLX) and Intel (IGCL) color-depth backends
- 🪟 Window-layout capture/restore, per-profile wallpaper
- 💻 ARM64 builds

**Shipped so far** — see the [changelog](CHANGELOG.md): verified profile engine with automatic
rollback (0.1.x), preset editor + hotkeys + layout editor + layout thumbnails + engine tests
(0.2.x), per-profile GPU color depth + profile overwrite (0.3.x), rebrand + generated asset
pipeline (0.4.x), Start menu preset shortcuts + in-app updates + the no-sleep apply engine
(0.6.x), crash logging + tray failure notifications + live theme switching + first-run and
settings polish (1.0), archive folders (1.1), AV receivers kept on for audio (1.2),
brightness sliders + per-profile input switching + switched-off monitors switched back on (1.3).

## Credits

Vantage stands on the shoulders of open-source pioneers:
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
